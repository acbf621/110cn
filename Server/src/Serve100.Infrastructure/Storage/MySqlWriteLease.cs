using System.Data;
using System.Diagnostics;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal sealed class MySqlWriteLease : IAsyncDisposable
{
    private readonly MySqlConnectionFactory _factory;
    private readonly string _name;
    private readonly Guid _databaseId;
    private readonly ulong _holder;
    private MySqlConnection? _dedicated;

    internal static MySqlWriteLease CreateForUnitTest(MySqlConnectionFactory factory)
        => new(factory, new MySqlConnection(), "test-lock", Guid.NewGuid(), 1, 1);

    private MySqlWriteLease(MySqlConnectionFactory factory, MySqlConnection dedicated,
        string name, Guid databaseId, ulong holder, long generation)
    {
        _factory = factory;
        _dedicated = dedicated;
        _name = name;
        _databaseId = databaseId;
        _holder = holder;
        Generation = generation;
    }

    public long Generation { get; }
    // Audit identity of this actual writer lifetime; never assigned to a login/account.
    internal Guid OperatorAuthority { get; } = Guid.NewGuid();
    internal MySqlRaidRuntime RaidRuntime { get; } = new();
    internal MySqlConnectionFactory Factory => _factory;

    public static async Task<MySqlWriteLease> AcquireAsync(
        MySqlConnectionFactory factory, Guid expectedDatabaseId, CancellationToken token,
        string? expectedModules = null, long? expectedGeneration = null, MySqlFirstWriterProof? firstWriter = null)
    {
        if (expectedDatabaseId == Guid.Empty)
            throw new ArgumentException("A MySQL logical database identity is required.", nameof(expectedDatabaseId));

        var db = await factory.OpenAsync(token, dedicated: true);
        try
        {
            string name = MySqlSchemaMigrations.LockName(factory);
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db, name, token);
            await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaMigrations.StateTable, token);
            var initial = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
            if (initial is null || initial.DatabaseId != expectedDatabaseId || initial.Phase != MySqlStoragePhase.Active)
                throw new InvalidOperationException("The selected MySQL database has not been activated for S9A1 writes.");
            if (expectedModules is not null && initial.Modules != expectedModules)
                throw new InvalidOperationException("The selected MySQL database belongs to a different storage module configuration.");
            // Trigger metadata requires DDL privileges. Maintenance verifies the
            // guards; runtime still verifies the complete table and its CHECKs.
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, initial.Modules, token, validateFateExchangeGuards: false);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, tx, " FOR UPDATE", token);
            if (state is null || state != initial)
                throw new InvalidOperationException("The MySQL activation state changed during startup validation.");
            if (expectedGeneration is long reviewed && state.WriterGeneration != reviewed)
                throw new InvalidOperationException("The MySQL writer generation has advanced since the reviewed backup.");
            await MySqlStorageActivation.VerifyFirstWriterAsync(db, tx, factory, state, firstWriter, token);

            using var command = db.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "SELECT CONNECTION_ID()";
            ulong holder = Convert.ToUInt64(await command.ExecuteScalarAsync(token));
            long generation = checked(state.WriterGeneration + 1);
            command.CommandText = """
                UPDATE s9a1_storage_state SET writer_generation=@generation,writer_connection=@holder
                WHERE singleton=1 AND phase='Active' AND write_admission_opened=1
                """;
            command.Parameters.AddWithValue("@generation", generation);
            command.Parameters.AddWithValue("@holder", holder);
            if (await command.ExecuteNonQueryAsync(token) != 1)
                throw new InvalidDataException("The MySQL writer generation could not be advanced.");
            token.ThrowIfCancellationRequested();
            await tx.CommitAsync(CancellationToken.None);
            return new(factory, db, name, expectedDatabaseId, holder, generation);
        }
        catch (Exception primary)
        {
            try { await db.DisposeAsync(); }
            catch (Exception cleanup) { primary.Data["MySqlLeaseCleanup"] = cleanup.GetType().FullName; }
            throw;
        }
    }

    public async Task<MySqlWriteTransaction> BeginWriteAsync(CancellationToken token,
        IsolationLevel isolation = IsolationLevel.ReadCommitted,
        [System.Runtime.CompilerServices.CallerMemberName] string? operation = null)
    {
        if (Volatile.Read(ref _dedicated) is null)
            throw new InvalidOperationException("The MySQL writer lease has been closed.");
        string diagnosticDetail = string.IsNullOrEmpty(operation) ? _name : $"{operation}({_name})";
        long started = Stopwatch.GetTimestamp();
        var db = await _factory.OpenAsync(token);
        MySqlTransaction? tx = null;
        try
        {
            tx = await db.BeginTransactionAsync(isolation, token);
            // Taking a shared lock on the generation row permits independent business
            // writes while fencing every writer against an exclusive takeover.
            // Combine the generation read and lock-holder check into a single round-trip.
            var (state, holder) = await MySqlSchemaMigrations.ReadStateWithLockHolderAsync(db, tx, " FOR SHARE", _name, token);
            if (state is null || state.DatabaseId != _databaseId || state.Phase != MySqlStoragePhase.Active ||
                state.WriterGeneration != Generation || state.WriterConnection != _holder)
                throw new InvalidOperationException("The MySQL writer generation is no longer active.");
            MySqlWriteTransaction.RequireHolder(holder, _holder);
            _factory.ObserveSlow("begin_write", started, diagnosticDetail);
            return new(db, tx, _name, _holder, token, _factory, started, diagnosticDetail);
        }
        catch (Exception primary)
        {
            try
            {
                try
                {
                    if (tx is not null)
                        await tx.DisposeAsync();
                }
                finally { await db.DisposeAsync(); }
            }
            catch (Exception cleanup) { primary.Data["MySqlWriteCleanup"] = cleanup.GetType().FullName; }
            throw;
        }
    }

    public async Task RequireOwnershipAsync(CancellationToken token)
    {
        var connection = Volatile.Read(ref _dedicated)
            ?? throw new InvalidOperationException("The MySQL writer lease has been closed.");
        using var command = MySqlWriteTransaction.OwnershipCommand(connection, null, _name);
        MySqlWriteTransaction.RequireHolder(await command.ExecuteScalarAsync(token), _holder);
    }

    public async ValueTask DisposeAsync()
    {
        var connection = Interlocked.Exchange(ref _dedicated, null);
        if (connection is not null)
            await connection.DisposeAsync();
    }
}

internal sealed class MySqlWriteTransaction(
    MySqlConnection connection, MySqlTransaction transaction, string lockName, ulong holder, CancellationToken token,
    MySqlConnectionFactory? factory = null, long startedTimestamp = 0, string? diagnosticDetail = null)
    : IDisposable
{
    private bool _attempted;
    private bool _committed;
    private bool _disposed;
    private Exception? _commitFailure;
    private readonly long _startedTimestamp = startedTimestamp == 0 ? Stopwatch.GetTimestamp() : startedTimestamp;
    private readonly string _diagnosticDetail = string.IsNullOrEmpty(diagnosticDetail) ? lockName : diagnosticDetail;
    public MySqlConnection Connection { get; } = connection;
    public MySqlTransaction Transaction { get; } = transaction;

    public void Commit()=>Commit(null);
    internal void Commit(Action? beforeCommit)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_attempted)
            throw new InvalidOperationException("The MySQL transaction already attempted to commit.");
        _attempted = true;
        long commitStarted = Stopwatch.GetTimestamp();
        try
        {
            token.ThrowIfCancellationRequested();
            using var ownership = OwnershipCommand(Connection, Transaction, lockName);
            RequireHolder(ownership.ExecuteScalar(), holder);
            token.ThrowIfCancellationRequested();
            beforeCommit?.Invoke();
            // Do not retry a COMMIT whose result might have been lost. Its caller
            // uses the original error and the persistent operation receipt to recover.
            Transaction.Commit();
            _committed = true;
            factory?.ObserveSlow("commit", commitStarted, _diagnosticDetail);
            factory?.ObserveSlow("write_transaction", _startedTimestamp, _diagnosticDetail);
        }
        catch (Exception error)
        {
            _commitFailure = error;
            factory?.ObserveSlow("commit_failed", commitStarted, _diagnosticDetail);
            throw;
        }
    }

    internal static MySqlCommand OwnershipCommand(MySqlConnection db, MySqlTransaction? tx, string name)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT IS_USED_LOCK(@name)";
        command.Parameters.AddWithValue("@name", name);
        return command;
    }

    internal static void RequireHolder(object? owner, ulong expected)
    {
        if (owner is null or DBNull || Convert.ToUInt64(owner) != expected)
            throw new InvalidOperationException("The dedicated MySQL writer lock was lost.");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            try { Transaction.Dispose(); }
            finally { Connection.Dispose(); }
            if (!_committed)
                factory?.ObserveSlow("write_rollback", _startedTimestamp, _diagnosticDetail);
        }
        catch (Exception cleanup) when (_commitFailure is not null)
        {
            _commitFailure.Data["MySqlWriteCleanup"] = cleanup.GetType().FullName;
        }
    }
}

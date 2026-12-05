#!/usr/bin/env bash
set -euo pipefail
if [[ $# -lt 2 || $# -gt 3 ]]; then
  echo "用法: bash publish-client-update.sh <版本号,如 1.0.1> <待发布文件目录> [输出目录,默认 ./client-updates]" >&2
  exit 2
fi
command -v python3 >/dev/null || { echo '需要 Python 3。' >&2; exit 1; }
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
version="$1"
source_dir="$2"
target_dir="${3:-$base/client-updates}"

python3 - "$version" "$source_dir" "$target_dir" <<'PY'
import hashlib, json, os, re, shutil, sys

version, src_root, dst_root = sys.argv[1], os.path.abspath(sys.argv[2]), os.path.abspath(sys.argv[3])
if not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]{0,79}', version):
    raise SystemExit('版本号仅允许字母、数字、点、横线或下划线。')
if not os.path.isdir(src_root):
    raise SystemExit('源目录不存在: ' + src_root)

def allowed(rel):
    low = rel.lower()
    ext = os.path.splitext(low)[1]
    return (
        low in ('script.pvf', 'dnf.exe', 'sk.dat', 'dstr.dat')
        or ('/' not in low and ext == '.dll')
        or (low.startswith('imagepacks2/') and ext == '.npk')
    )

files_dir = os.path.join(dst_root, 'files')
os.makedirs(files_dir, exist_ok=True)
entries = []
for cur, _, names in os.walk(src_root):
    for name in sorted(names):
        full = os.path.join(cur, name)
        if not os.path.isfile(full):
            continue
        rel = os.path.relpath(full, src_root).replace('\\', '/')
        if not allowed(rel):
            print('跳过不在白名单内的文件:', rel)
            continue
        h = hashlib.sha256()
        size = 0
        with open(full, 'rb') as f:
            while chunk := f.read(1024 * 1024):
                h.update(chunk)
                size += len(chunk)
        digest = h.hexdigest().upper()
        blob = os.path.join(files_dir, digest)
        if not os.path.exists(blob):
            tmp = blob + '.tmp'
            shutil.copy2(full, tmp)
            os.replace(tmp, blob)
        entries.append({'path': rel, 'size': size, 'sha256': digest})

if not entries:
    raise SystemExit('未在源目录找到可发布的客户端资源文件（如 Script.pvf / DNF.exe / ImagePacks2/*.npk）。')

manifest = {
    'schema': 1,
    'profile': 's9a1-110cn-v1',
    'version': version,
    'files': sorted(entries, key=lambda item: item['path'].lower()),
}
tmp_manifest = os.path.join(dst_root, 'manifest.json.tmp')
with open(tmp_manifest, 'w', encoding='utf-8') as f:
    json.dump(manifest, f, ensure_ascii=False, indent=2)
os.replace(tmp_manifest, os.path.join(dst_root, 'manifest.json'))
print(f'已发布 110CN 更新版本 {version}，共 {len(entries)} 个文件 -> {dst_root}')
PY

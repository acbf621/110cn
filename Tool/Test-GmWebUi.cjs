const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const source = fs.readFileSync(require('node:path').join(__dirname,'../Server/src/Serve100.Host/GmWeb/s9a1.js'),'utf8').replace(/\nrefresh\(\);\s*$/, '\n');
function node() { return {children:[],classList:{toggle(){}},replaceChildren(){this.children=[]},append(...items){this.children.push(...items)},querySelectorAll(){return []},value:'',textContent:''}; }
async function scenario(priorStatus) {
  let stored = '[]'; const nodes = new Map();
  const context = vm.createContext({console,Date,JSON,Error,Number,URLSearchParams,setTimeout,clearTimeout,
    localStorage:{getItem(){return stored},setItem(key,value){stored=value}},
    document:{getElementById(id){if(!nodes.has(id))nodes.set(id,node());return nodes.get(id)},createElement:node,querySelectorAll(){return []}},
    fetch:async()=>({ok:false,status:409,json:async()=>({status:'Rejected',error:'Target is offline'})})});
  vm.runInContext(source, context);
  vm.runInContext(`state={sourceIdentity:'same-source',token:'test'};
    globalThis.record={request:{characterId:1,templateId:110,count:3,requestId:'fixed-operation',sourceIdentity:'same-source'},
    status:${JSON.stringify(priorStatus)},target:'Test',name:'Test item',created:new Date().toISOString(),result:{messageId:123}};save(record);`,context);
  await vm.runInContext('deliver(record)', context);
  return JSON.parse(stored)[0];
}
(async()=>{
  assert.equal((await scenario('unknown')).status,'unknown','lost reply then offline retry must remain unresolved');
  assert.equal((await scenario('submitted')).status,'unknown','reloaded submitted request may have committed');
  assert.equal((await scenario('confirmed')).status,'confirmed','a failed recheck must preserve confirmed receipt');
  assert.equal((await scenario('prepared')).status,'rejected','first attempt definitive rejection can be corrected');
  console.log('PASS: lost-reply/offline-retry, reload, confirmed receipt preservation, initial rejection');
})().catch(error=>{console.error(error);process.exitCode=1});

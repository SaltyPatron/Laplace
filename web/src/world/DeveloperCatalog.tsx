import { useState } from 'react';
import { Link } from 'react-router-dom';
import { Button, Field, Input, Muted, Panel, ReadStatus, Stack, useReadResource } from '@ui';
import { apiFetch, apiGet, laplaceHeaders } from '../api/client';
import { useAppStore } from '../store';

interface Operation { name:string; description:string; contract:unknown }
type Schema = {info:{version:string};paths:Record<string,Record<string,{summary?:string;tags?:string[]}>>};
const version='2025-06-18';

async function tools(tenant:string,signal:AbortSignal) {
  const headers:Record<string,string>={...laplaceHeaders({tenant}),Accept:'application/json, text/event-stream'};
  const endpoint='/v1/mcp';
  async function rpc(method:string,id?:number,params:object={}) {
    const response=await apiFetch(endpoint,{method:'POST',headers,signal,credentials:'same-origin',
      body:JSON.stringify({jsonrpc:'2.0',method,id,params})});
    if(!response.ok) throw new Error(response.status===401?'Sign in again or check the client credential.'
      :response.status===403?'This identity cannot inspect the MCP catalog.':`MCP unavailable (HTTP ${response.status}).`);
    if(method==='initialize'){
      const session=response.headers.get('Mcp-Session-Id');
      if(!session) throw new Error('MCP session unavailable.');
      headers['Mcp-Session-Id']=session;
    }
    if(id===undefined) return;
    const body=await response.json();
    if(body.id!==id || body.error || !body.result) throw new Error('MCP discovery failed.');
    return body.result;
  }
  try {
    const init=await rpc('initialize',1,{protocolVersion:version,capabilities:{},clientInfo:{name:'laplace-web',version:'1'}});
    if(init.protocolVersion!==version) throw new Error('Unsupported MCP protocol version.');
    headers['MCP-Protocol-Version']=version;
    await rpc('notifications/initialized');
    const list=await rpc('tools/list',2);
    if(!Array.isArray(list.tools)) throw new Error('Missing tool catalog.');
    return {version:init.serverInfo?.version,rows:list.tools.map((t:{name:string;description:string;inputSchema:unknown})=>
      ({name:t.name,description:t.description,contract:t.inputSchema})) as Operation[]};
  } finally {
    if(headers['Mcp-Session-Id']) {
      const closed=await apiFetch(endpoint,{method:'DELETE',headers,signal:AbortSignal.timeout(5000),credentials:'same-origin'});
      if(!closed.ok && closed.status!==404) throw new Error('Could not confirm MCP session closure.');
    }
  }
}

export function DeveloperCatalog(){
  const {tenant,authorityRevision,authUser,servicePrincipal,devPrincipal}=useAppStore();
  const [channel,setChannel]=useState<'HTTP'|'MCP'>('HTTP');
  const [filter,setFilter]=useState('');
  const [limit,setLimit]=useState(15);
  const catalog=useReadResource({
    key:JSON.stringify(['catalog',channel,tenant,authorityRevision]),enabled:false,
    read:async signal=>{
      if(channel==='MCP') return tools(tenant,signal);
      const doc=await apiGet<Schema>('/openapi/v1.json',{tenant,signal});
      if(!doc.paths) throw new Error('The HTTP contract was unavailable.');
      const rows:Operation[]=Object.entries(doc.paths).flatMap(([path,operations])=>Object.entries(operations)
        .filter(([verb])=>/^(get|post|put|patch|delete|head|options)$/i.test(verb))
        .map(([verb,op])=>({name:verb.toUpperCase()+' '+path,description:op.summary || op.tags?.join(', ') || '',contract:op})));
      return {version:doc.info.version,rows};
    },
  });
  const matches=catalog.data?.rows.filter(row=>(row.name+' '+row.description).toLowerCase().includes(filter.toLowerCase()));
  return <Panel title="Clients and contracts"><Stack>
    <p>{authUser?'Browser account':servicePrincipal?'Service credential':devPrincipal?'Development principal':'Guest'} · workspace <code>{tenant}</code></p>
    <Muted>Browser sessions use your membership. Applications use a workspace key. Store it outside your code and send Authorization: Bearer YOUR_API_KEY.</Muted>
    <div><Link to="/settings?section=clients">Manage API clients</Link> · <Link to="/billing">Workspace usage</Link></div>
    <p>Search HTTP for models, query, embeddings, rerank or machine-cost. MCP tools have independent schemas. There is no verified CLI or MCP equivalent for this full entity response.</p>
    <Muted>Discovery only. Loading MCP opens and closes a temporary session. A listed operation may require additional permissions, incur charges, write data or contact another service.</Muted>
    <label>Catalog <select value={channel} onChange={e=>{setChannel(e.target.value as typeof channel);setFilter('');setLimit(15)}}>
      <option>HTTP</option><option>MCP</option></select></label>
    <Button disabled={catalog.busy} onClick={()=>void catalog.refresh()}>Load {channel} catalog</Button>
    <ReadStatus resource={catalog} label={channel+' discovery'}/>
    {matches && <><Field label="Filter operations"><Input value={filter} onChange={e=>{setFilter(e.target.value);setLimit(15)}}/></Field>
      <Muted>{matches.length} matches · version {catalog.data?.version ?? 'unavailable'}</Muted>
      {matches.slice(0,limit).map(row=><details key={row.name}><summary>{row.name}</summary>
        <p>{row.description}</p><pre>{JSON.stringify(row.contract,null,2)}</pre></details>)}
      {matches.length>limit && <Button onClick={()=>setLimit(limit+15)}>Show more operations</Button>}</>}
  </Stack></Panel>;
}

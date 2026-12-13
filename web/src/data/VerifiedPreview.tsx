import { useEffect, useState } from 'react';
import { Muted } from '@ui';

function mediaType(bytes:Uint8Array){
  const has=(offset:number,signature:string)=>[...signature].every((char,i)=>bytes[offset+i]===char.charCodeAt(0));
  if(has(0,'\x89PNG\r\n\x1a\n')) return 'image/png';
  if(has(0,'\xff\xd8\xff')) return 'image/jpeg';
  if(has(0,'RIFF') && has(8,'WEBP')) return 'image/webp';
  if(has(0,'RIFF') && has(8,'WAVE')) return 'audio/wav';
  if(has(0,'ID3')) return 'audio/mpeg';
  if(has(4,'ftyp')) return 'video/mp4';
  return '';
}

export function VerifiedPreview({buffer}:{buffer:ArrayBuffer}){
  const bytes=new Uint8Array(buffer,0,Math.min(buffer.byteLength,64));
  const type=mediaType(bytes);
  const [url,setUrl]=useState('');
  const [failed,setFailed]=useState(false);
  useEffect(()=>{
    if(!type) return;
    const path=URL.createObjectURL(new Blob([buffer],{type}));
    setUrl(path);
    return ()=>URL.revokeObjectURL(path);
  },[type,buffer]);
  return <section aria-label="Verified bytes">
    <p>Verified {buffer.byteLength.toLocaleString()} bytes · first {bytes.length} unsigned byte values</p>
    <p>{Array.from(bytes).join(' ')}</p>
    {failed || !type ? <Muted>No supported media preview. The byte values remain available.</Muted> :
      url && (type.startsWith('image/') ? <img style={{maxWidth:'100%'}} src={url} alt="Recovered file" onError={()=>setFailed(true)}/> :
      type.startsWith('audio/') ? <audio controls style={{maxWidth:'100%'}} src={url} onError={()=>setFailed(true)}/> :
      <video controls style={{maxWidth:'100%'}} src={url} onError={()=>setFailed(true)}/>)}
  </section>;
}

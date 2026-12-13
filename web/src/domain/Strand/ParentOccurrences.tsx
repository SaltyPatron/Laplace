import { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { Button, ReadStatus, useReadResource } from '@ui';
import { useAppStore } from '../../store';
import { useExploreStore } from '../../explore/store';
import { readEntity } from '../../data/facets';
import { occurrences, vertexContext } from '../../data/occurrence';
import styles from './Strand.module.css';

export function ParentOccurrences({child, parent}: {child: string; parent: string}) {
  const {tenant, quoteId, authorityRevision, setExploreSeedPrompt} = useAppStore();
  const quote = useExploreStore(s => s.quoteId) || quoteId;
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const result = useReadResource({
    key: JSON.stringify(['parent-occurrences', parent, child, quote]), enabled: false,
    read: async signal => occurrences(await readEntity(parent, {tenant, quoteId:quote, signal}), child),
  });
  const marker = [parent, child].join('-');
  return <div className={styles.occurrences}>
    <Button data-return-key={marker} variant="ghost" size="sm" aria-expanded={open} onClick={() => {
      if (!open) void result.refresh();
      setOpen(!open);
    }}>{open ? 'Hide positions' : 'Inspect positions'}</Button>
    {open && <>
      <ReadStatus label="Parent path" resource={result} />
      {result.status === 'ready' && result.data && <>
        <p><Link to={`/explore/entity/${parent}?lens=made-of`}>Parent {parent}</Link> → <code>{child}</code></p>
        {result.data.map(({tier,hits}) => <section key={tier ?? 'unknown'}>
        <p>{tier == null ? 'Parent tier unavailable' : `Parent tier ${tier}`}</p>
        <ol>{hits.map(({part, start, end}) => {
          const context = `vertex ${part.ordinal} · logical position ${start === end ? start : start + '–' + end} · ${vertexContext(part.flags)}`;
          return <li key={part.ordinal} value={part.ordinal}>{context}{' '}
            <Button data-return-origin={marker} size="sm" variant="ghost" onClick={() => {
              setExploreSeedPrompt(`Explain entity ${child} in parent ${parent}${tier == null ? '' : ' at tier ' + tier} at ${context}.`);
              navigate('/chat', {state:{subject:child, parent, tier, ordinal:part.ordinal, revision:authorityRevision}});
            }}>Ask about this occurrence</Button>{' '}
            <a download={['occurrence',parent,tier,part.ordinal].join('-') + '.json'}
              href={'data:application/json;charset=utf-8,' + encodeURIComponent(JSON.stringify({
                parent, child, tier:tier ?? null, vertex:part.ordinal, flags:part.flags, start, end,
                run_length:part.run_length, request:'GET /v1/explore/entities/' + parent,
              }))}>Download occurrence JSON</a>
          </li>;
        })}</ol>
        </section>)}
      </>}
    </>}
  </div>;
}

import { useEffect, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { Badge, Muted, Tab, TabList } from '@ui';
import { BlindMatchupWorkspace } from './BlindMatchupWorkspace';
import { CombineWorkspace } from './CombineWorkspace';
import { GraphleWorkspace } from './GraphleWorkspace';
import { HighwayRaceWorkspace } from './HighwayRaceWorkspace';
import { ProvenanceDetectiveWorkspace } from './ProvenanceDetectiveWorkspace';
import styles from './ArenaView.module.css';

type ArenaTab = 'combine' | 'highway_race' | 'graphle' | 'provenance_detective' | 'blind_matchup';

const ARENA_TABS: { id: ArenaTab; label: string; summary: string }[] = [
  { id: 'combine', label: 'Craft (COMBINE)', summary: 'Constructive discovery, Merkle pairing, 4D midpoint, and witnessed bridge strands' },
  { id: 'highway_race', label: 'Highway Race', summary: 'Live hop-by-hop traversal from Start to Target across attested mesh neighbors' },
  { id: 'graphle', label: 'Graphle', summary: 'Spoiler-free deduction from tier, 64-bit highway mask, and 4D quadrant clues' },
  { id: 'provenance_detective', label: 'Provenance Detective', summary: 'Identify the true highest-standing witness behind an attested claim' },
  { id: 'blind_matchup', label: 'Blind Matchup', summary: 'Anonymized head-to-head of two Laplace firmware profiles with OODA reveal' },
];

export function ArenaView() {
  const navigate = useNavigate();
  const slug = useParams()['*']?.replace(/\/$/, '').replaceAll('-', '_');
  const match = ARENA_TABS.find(t => t.id === slug);
  const tab = match?.id ?? 'combine';
  const [visited, setVisited] = useState<Record<ArenaTab, boolean>>({
    combine: false,
    highway_race: false,
    graphle: false,
    provenance_detective: false,
    blind_matchup: false,
  });
  const activeTab = ARENA_TABS.find((t) => t.id === tab) ?? ARENA_TABS[0];

  useEffect(() => {
    setVisited(prev => prev[tab] ? prev : {...prev,[tab]:true});
  }, [tab]);
  const selectTab = (next:ArenaTab) => navigate('/arena/' + next.replaceAll('_','-'));

  return (
    <div className={styles.page}>
      <header className={styles.hero}>
        <div>
          <h2>Knowledge Arena &amp; Constructive Discovery</h2>
          {slug && !match && <p role="status">Unknown mode. Showing Craft.</p>}
          <Muted>{activeTab.summary}</Muted>
          <Muted>Links open the selected mode. Rounds stay here until you reload or leave Arena. Open evidence in another tab to keep a round.</Muted>
        </div>
        <Badge>Live substrate · 4D geometry · Fisher consensus</Badge>
      </header>

      <TabList className={styles.tabList} aria-label="Knowledge Arena modes">
        {ARENA_TABS.map((item) => (
          <Tab
            key={item.id}
            id={`arena-tab-${item.id}`}
            aria-controls={`arena-panel-${item.id}`}
            selected={tab === item.id}
            className={`${styles.tabButton} ${tab === item.id ? styles.tabActive : ''}`}
            onClick={() => selectTab(item.id)}
          >
            {item.label}
          </Tab>
        ))}
      </TabList>

      {ARENA_TABS.map((item) => {
        const isActive = tab === item.id;
        const shouldMount = visited[item.id] || isActive;
        return (
          <div
            key={item.id}
            id={`arena-panel-${item.id}`}
            role="tabpanel"
            aria-labelledby={`arena-tab-${item.id}`}
            hidden={!isActive}
            className={styles.panelWrap}
          >
            {shouldMount && item.id === 'combine' && <CombineWorkspace />}
            {shouldMount && item.id === 'highway_race' && <HighwayRaceWorkspace />}
            {shouldMount && item.id === 'graphle' && <GraphleWorkspace />}
            {shouldMount && item.id === 'provenance_detective' && <ProvenanceDetectiveWorkspace />}
            {shouldMount && item.id === 'blind_matchup' && <BlindMatchupWorkspace />}
          </div>
        );
      })}
    </div>
  );
}

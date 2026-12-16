import { GraphTab } from '../../explore/entity/tabs/GraphTab';
import { useInspector, useEntityLabels } from '../../shell/inspector';

// The native graph has its own identity and neighborhood. Full entity detail
// would also walk every strand and realize the document before this request.
export default function GraphLens({ id }: { id: string }) {
  const inspector = useInspector();
  const label = useEntityLabels(s => s.labels[id]);
  return <GraphTab centerId={id} centerLabel={label || id} edgesOut={[]} edgesIn={[]}
    walkPath={[]} onNodeClick={(node) => inspector.open(node)} />;
}

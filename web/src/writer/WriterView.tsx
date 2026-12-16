import { Route, Routes } from 'react-router-dom'
import Desk from './Desk'
import { Stage } from './Interview'
import { Showcase } from './Library'

export default function WriterView() {
  return <Routes>
    <Route index element={<div className="writerWorkspace" data-workspace-fill=""><Desk /></div>} />
    <Route path="stage" element={<Stage />} />
    <Route path="studios" element={<Showcase />} />
  </Routes>
}

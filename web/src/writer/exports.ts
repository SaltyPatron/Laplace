import { throughBeat } from './perspective'
import { active, replay, projection, type Story } from './story'

export const fileTypes: Record<string, string> = {
  Fountain: 'fountain',
  Markdown: 'md',
  Prose: 'txt',
  'Plain text': 'txt',
  'Final Draft': 'fdx',
  ChordPro: 'cho',
  'Cue sheet': 'md',
  'Spotting sheet': 'md',
}
const xml = (s: string) => s.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
const directive = (s: string) => s.replace(/[{}\r\n]/g, ' ')
export function productionExport(story: Story, pov: string, format: string, through?: string) {
  const c = active(story)
  const director = pov === 'director'
  const title = director ? story.title : 'Reading'
  const rows = replay(c)
  const sections = c.production?.sections ?? []
  if (format === 'Spotting sheet') {
    if (!director || through) return ''
    const cues = [...(c.production?.audioCues ?? [])].sort((a, b) => a.startTick - b.startTick)
    if (!cues.length) return ''
    return [
      '# ' + title + ' — Spotting sheet',
      ...cues.map((x) =>
        [
          '## ' + x.startTick + ' – ' + x.endTick + ' · ' + x.title,
          [
            x.kind,
            x.isDiegetic ? 'In scene' : 'Underscore',
            c.scenes.find((y) => y.id === x.sceneSessionId)?.title,
            sections.find((y) => y.id === x.timelineSectionId)?.title,
            [...c.cast, ...(c.production?.entities ?? [])].find((y) => y.id === x.linkedEntityId)?.name,
          ]
            .filter(Boolean)
            .join(' · '),
          [
            x.keySignature,
            x.tempoBpm != null ? x.tempoBpm + ' BPM' : '',
            x.timeSignature,
            x.chordProgression,
            x.instrumentation,
            x.mood,
          ]
            .filter(Boolean)
            .join(' · '),
          x.lyricsOrCueNotes,
        ]
          .filter(Boolean)
          .join('\n\n'),
      ),
    ].join('\n\n')
  }
  const text: string[] = []
  const credits = new Map<string, number>()
  const para = (type: string, value: string) =>
    text.push('<Paragraph Type="' + type + '"><Text>' + xml(value) + '</Text></Paragraph>')
  let last = ''
  for (const m of throughBeat(rows, pov, through)) {
    const v = projection(m, pov)
    if (!v?.text.trim()) continue
    const { scene, beat: b } = m
    if (last !== scene.id) {
      last = scene.id
      const heading =
        director || pov === 'audience' ? scene.slug || scene.title : 'Scene ' + (c.scenes.indexOf(scene) + 1)
      const section = director
        ? sections.find((y) => y.id === scene.session?.timelineSectionId)?.title
        : undefined
      if (format === 'Final Draft') para('Scene Heading', heading)
      else if (format === 'ChordPro') text.push('{comment: ' + directive(section || heading) + '}')
      else text.push('## ' + [section, heading].filter(Boolean).join(' · '))
      if (director && scene.session?.directorPrompt && format !== 'Final Draft')
        text.push(
          format === 'ChordPro'
            ? '{comment: ' + directive(scene.session.directorPrompt) + '}'
            : scene.session.directorPrompt,
        )
    }
    if (format === 'Final Draft') {
      if (b.kind === 'Dialogue' || b.kind === 'Lyric') {
        para('Character', v.name)
        if (b.route || b.language)
          para('Parenthetical', '(' + [b.route, b.language].filter(Boolean).join(' · ') + ')')
        para(b.kind === 'Lyric' ? 'Lyrics' : 'Dialogue', v.text)
        if (director && b.subtitle) para('Action', '[Subtitle] ' + b.subtitle)
      } else
        para(
          'Action',
          b.kind === 'Note' ? '[[ ' + v.text + ' ]]' : b.route ? '[' + b.route + '] ' + v.text : v.text,
        )
    } else if (format === 'ChordPro') {
      text.push(
        b.kind === 'Sound'
          ? '{comment: ' + directive(v.text) + '}'
          : '# ' + directive([v.name, b.route].filter(Boolean).join(' · ')) + '\n' + v.text,
      )
    } else {
      text.push('**' + v.name + '** [' + [b.kind, b.route].filter(Boolean).join(' · ') + '] ' + v.text)
      const source = b.origin ? b.origin.sourceKind + (b.revised ? ' · revised by writer' : '') : 'Writer'
      credits.set(source, (credits.get(source) ?? 0) + 1)
    }
  }
  if (!text.length) return ''
  if (format === 'Final Draft')
    return (
      '<?xml version="1.0" encoding="UTF-8"?>\n<FinalDraft DocumentType="Script" Template="No" Version="1"><Content>\n' +
      text.join('\n') +
      '\n</Content></FinalDraft>'
    )
  if (format === 'ChordPro') return ['{title: ' + directive(title) + '}', ...text].join('\n\n')
  if (director) text.push('## Source credits', ...[...credits].map(([k, n]) => k + ' · ' + n))
  return ['# ' + title + ' — Ensemble cue sheet', ...text].join('\n\n')
}

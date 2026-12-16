import { active, beat, blank, fact, scene, type Citation } from './story'

// These are authored readings of the cited documents. They do not create
// witnesses for the publisher, a laboratory or the people in a case.
const documents = {
  ticket: ['FBI · Plane ticket', 'https://www.fbi.gov/history/artifacts/d-b-cooper-plane-ticket'],
  case: [
    'FBI · D.B. Cooper Hijacking',
    'https://www.fbi.gov/history/cases-and-criminals/db-cooper-hijacking',
  ],
  update: [
    'FBI Seattle · Investigation update',
    'https://www.fbi.gov/contact-us/field-offices/seattle/news/press-releases/update-on-investigation-of-1971-hijacking-by-d.b.-cooper',
  ],
  circular: [
    'FBI Vault · Description circular',
    'https://vault.fbi.gov/D-B-Cooper%20/D.B.%20Cooper%20Part%2027#page=198',
  ],
  arrival: [
    'FBI Vault · Flight 305 airtel',
    'https://vault.fbi.gov/D-B-Cooper%20/D.B.%20Cooper%20Part%2008/at_download/file#page=22',
  ],
  cash: [
    'Scientific Reports · Diatoms and burial timelines',
    'https://pmc.ncbi.nlm.nih.gov/articles/PMC7400570/',
  ],
  lab: [
    'Journal of Forensic Sciences · Automated particle analysis',
    'https://onlinelibrary.wiley.com/doi/full/10.1111/1556-4029.70372',
  ],
}
type Document = keyof typeof documents
const alias = 'D.B. Cooper',
  name = 'Dan Cooper',
  flight = 'Flight 305',
  tie = 'Black clip-on tie',
  ransom = 'Ransom money',
  find = 'Tena Bar bills',
  sample = 'Stub #675',
  study = '2024 knot scan',
  titanium = 'Pure titanium',
  file = 'NORJAK'
export function cooper() {
  const s = blank(
    'D.B. Cooper',
    'Investigation',
    'From the ticket counter to the microscope. Open Story timelines → Sources to follow an object across records. Selected documents, editorial paraphrases and unresolved questions.',
  )
  const c = active(s)
  c.name = 'Documentary record'
  c.scenes = []
  function chapter(title: string, slug: string) {
    const sc = scene(title, [])
    sc.slug = slug
    sc.beats = []
    c.scenes.push(sc)
  }
  function note(
    doc: Document,
    locator: string,
    subject: string,
    predicate: string,
    target: string,
    text: string,
    kind: Citation['kind'] = 'Record',
    excerpt = '',
    mode: 'Shows' | 'Denies' = 'Shows',
  ) {
    const [source, url] = documents[doc]
    const open = kind === 'Question' || kind === 'Interpretation'
    const f = {
      ...fact(),
      category: 'History',
      subject,
      predicate,
      target,
      source,
      truth: open ? ('Open' as const) : mode === 'Denies' ? ('False' as const) : ('True' as const),
      citation: { kind, url, locator, excerpt },
    }
    c.facts.push(f)
    c.scenes
      .at(-1)!
      .beats.push(beat(text, { mode, fact: f.id, kind: kind === 'Question' ? 'Note' : 'Action' }))
  }
  chapter('One ticket, two names', 'PORTLAND · 24 NOV 1971')
  note(
    'ticket',
    'Ticket caption',
    'One-way ticket',
    'bears the name',
    name,
    'The passenger pays cash at the Northwest Orient counter in Portland, Oregon. The destination is Seattle.',
    'Record',
    'under the name Dan Cooper',
  )
  note(
    'case',
    'Opening paragraphs',
    name,
    'buys passage on',
    flight,
    'On November 24, 1971, the passenger books Northwest Orient Flight 305.',
    'Record',
    'He used cash to buy a one-way ticket on Flight #305',
  )
  note(
    'case',
    'Final paragraphs · initials',
    name,
    'becomes known in the press as',
    alias,
    'The FBI attributes the initials to an apparent press error. A different man with those initials was questioned and excluded.',
  )
  note(
    'ticket',
    'Investigation history',
    alias,
    'is the subject of',
    file,
    'Investigators shorten Northwest Hijacking to NORJAK.',
  )
  note(
    'case',
    'Opening and closing paragraphs',
    alias,
    'has what verified',
    'legal name?',
    'Which record, if any, establishes the passenger’s legal name?',
    'Question',
  )
  chapter('An artist’s composite', 'DESCRIPTION CIRCULAR · FLIGHT 305')
  note(
    'circular',
    'Part 27 · p. 198 · appearance',
    alias,
    'is described as',
    'mid-forties',
    'The circular estimates height at 5 ft 10 in to 6 ft and weight at 170 to 180 pounds. These are estimates.',
    'Observation',
  )
  note(
    'circular',
    'Part 27 · p. 198 · hair and eyes',
    alias,
    'is described with',
    'dark hair',
    'The description gives dark hair parted on the left. Eye colour is tentative. Dark wraparound glasses appear later in the flight.',
    'Observation',
  )
  note(
    'circular',
    'Part 27 · p. 198 · voice',
    alias,
    'is reported to have',
    'a low voice',
    'The description gives no definite regional accent.',
    'Observation',
  )
  note(
    'circular',
    'Part 27 · p. 198 · characteristic',
    alias,
    'is reported to smoke',
    'Raleigh filter cigarettes',
    'A brand appears in the description alongside a dark suit, white shirt and narrow black tie.',
    'Observation',
  )
  note(
    'case',
    'Before takeoff',
    alias,
    'orders',
    'bourbon and soda',
    'Before departure, the passenger orders a drink.',
  )
  chapter('Two legs of a flight', 'PORTLAND → SEATTLE → RENO · 24 NOV 1971')
  note(
    'case',
    'In-flight account',
    flight,
    'has a demand for',
    ransom,
    'A flight attendant carries instructions to the captain. The case history gives the sum as $200,000 in twenties and records a request for four parachutes.',
  )
  note(
    'case',
    'Seattle exchange',
    ransom,
    'has a face value of',
    '$200,000',
    'At Seattle the passenger receives the money and parachutes. The crew releases 36 passengers.',
  )
  note(
    'ticket',
    'Departure from Seattle',
    flight,
    'is directed toward',
    'Mexico City',
    'Several crew members remain aboard for the next leg. Mexico City is the requested destination.',
  )
  note(
    'ticket',
    'Evening chronology',
    alias,
    'is reported to leave',
    flight,
    'The FBI places the jump shortly after 8 p.m. between Seattle and Reno, with the money.',
  )
  note(
    'arrival',
    'Part 08 · p. 22 · Reno arrival',
    flight,
    'lands at',
    'Reno',
    'At the Reno stop, the passenger and the ransom are missing from the aircraft.',
  )
  note(
    'case',
    'After the jump',
    alias,
    'has what',
    'fate after the flight?',
    'Where did he land, and did he survive? The flight record ends without either answer.',
    'Question',
  )
  chapter('The tie left behind', 'AIRCRAFT EVIDENCE · SEATTLE')
  note(
    'case',
    'Tie photograph',
    alias,
    'wore',
    tie,
    'The FBI identifies the black tie as a J.C. Penney tie. The particle study describes the clip-on knot.',
    'Record',
    'this black J.C. Penney tie',
  )
  note(
    'lab',
    'Introduction · fig. 1 and abstract',
    tie,
    'was left aboard',
    flight,
    'The paper describes the tie left in the aircraft and shows the knot in visible and ultraviolet light.',
  )
  note(
    'lab',
    '§5 · evidence history',
    tie,
    'is stored by',
    'FBI Seattle',
    'The authors describe earlier transfers to other FBI offices and a crime lab. They also note a 2001 removal for DNA testing.',
  )
  note(
    'case',
    'Tie photograph',
    tie,
    'yielded',
    'DNA sample',
    'The FBI reports recovering a sample from the tie. The caption gives no identification of its contributor.',
    'Record',
    'provided us with a DNA sample',
  )
  note(
    'case',
    'Tie photograph',
    'DNA sample',
    'came from which',
    'contributor?',
    'Whose DNA was recovered? Possession, wearing and biological contribution are separate questions.',
    'Question',
  )
  chapter('Three bundles', 'TENA BAR · 10 FEB 1980')
  note(
    'cash',
    'Introduction · fig. 1',
    find,
    'were found by',
    'Brian Ingram',
    'On February 10, 1980, Brian Ingram uncovers three deteriorated bundles along the Columbia River at Tena Bar.',
    'Record',
    'three bundles of twenty dollar bills',
  )
  note(
    'cash',
    'Introduction · fig. 1',
    find,
    'were buried at',
    'Tena Bar',
    'The authors place the discovery north of Portland on a Columbia River beach.',
  )
  note(
    'case',
    'Money photograph and 1980 discovery',
    find,
    'match serial numbers of',
    ransom,
    'The FBI connects the recovered twenties to the ransom through their serial numbers.',
  )
  note(
    'case',
    '1980 discovery',
    find,
    'total',
    '$5,800',
    'The FBI gives an exact total of $5,800. The diatom paper rounds the find to about $6,000.',
  )
  note(
    'cash',
    'Introduction · discovery',
    find,
    'are described approximately as',
    'about $6,000',
    'The paper describes three bundles. This is the same recovery as the FBI account.',
  )
  note(
    'cash',
    'Discussion · competing explanations',
    find,
    'reached the bank by what',
    'route?',
    'Who or what brought the money to the riverbank? No chain of possession follows from a serial number.',
    'Question',
  )
  chapter('A bill under glass', 'SCIENTIFIC REPORTS · 2020')
  note(
    'cash',
    'Abstract and fig. 1',
    find,
    'include',
    'Sampled bill',
    'The study examines material from a recovered twenty. Its diagram marks the sampled areas.',
    'Observation',
  )
  note(
    'cash',
    'Results and discussion',
    'Sampled bill',
    'carries',
    'Diatoms',
    'The authors report microscopic remains of algae on the banknote.',
    'Observation',
  )
  note(
    'cash',
    'Discussion · seasonal abundance',
    'Diatoms',
    'suggest',
    'warm-season immersion',
    'The authors favour immersion in warmer months before burial, separated in time from the November flight. This is an interpretation of one bill.',
    'Interpretation',
  )
  note(
    'cash',
    'Discussion · limits',
    'Sampled bill',
    'was immersed in which',
    'year?',
    'The proposed seasonal constraint supplies neither a calendar year nor a depositor.',
    'Question',
  )
  chapter('Two shards', 'TIE SAMPLES · 2008 AND 2016')
  note(
    'lab',
    '§2.1 · sampling',
    tie,
    'supplied',
    'Group 1 samples',
    'Adhesive sampling stubs lifted particles from several parts of the tie. The initial manual survey examined roughly 700 particles.',
  )
  note(
    'lab',
    '§4.1.1 · fig. 4',
    'Group 1 samples',
    'contained two shards of',
    titanium,
    'The manual search found two metallic titanium fragments. One showed stainless steel smeared into its surface.',
    'Observation',
    'two metallic shards of pure titanium metal',
  )
  note(
    'lab',
    '§4.1.1 · material comparison',
    titanium,
    'differs from',
    'alloyed SST titanium',
    'The authors distinguish the pure metal from the alloyed titanium used for Boeing’s supersonic transport project.',
  )
  note(
    'lab',
    '§4.1.1 · occupational speculation',
    titanium,
    'identifies which',
    'employer?',
    'Can the shards identify a Boeing employee? No employment record links this trace to a named person.',
    'Question',
  )
  note(
    'lab',
    '§2.2 · automated analysis',
    tie,
    'supplied material for',
    '2016 survey',
    'The first automated survey produced about 110,000 spectra from ten stubs. Relocating specific particles proved difficult.',
  )
  note(
    'lab',
    '§4.1.1 · comparison',
    '2016 survey',
    'confirmed additional particles of',
    titanium,
    'Neither automated survey added a definite titanium metal particle to the two manual finds.',
    'Observation',
    '',
    'Denies',
  )
  chapter('What the rescan changed', 'KNOT SAMPLE · 2024')
  note(
    'lab',
    '§2.3 · reanalysis',
    tie,
    'supplied',
    sample,
    'One sampling stub comes from the centre of the knot. Its number is 675.',
  )
  note(
    'lab',
    '§2.3 and fig. 1',
    sample,
    'was examined in',
    study,
    'The later scan covers one stub and locates about 180,000 particles. Its sensitivity and sample area differ from the earlier survey.',
  )
  note(
    'lab',
    '§4.1.1',
    study,
    'confirmed additional particles of',
    titanium,
    'The absence of further confirmed metal in the new scan leaves the earlier observation in the record.',
    'Observation',
    '',
    'Denies',
  )
  note(
    'lab',
    '§4.1.2',
    '2016 survey',
    'flagged three possible',
    'Titanium–antimony particles',
    'The earlier spectra prompted comparison with a patent. The original candidates could not be relocated.',
    'Observation',
  )
  note(
    'lab',
    '§4.1.2 · fig. 5',
    study,
    'flagged 17',
    'Titanium–antimony particles',
    'Twelve of 17 candidates were relocated and studied more closely. A combined signal could come from adjacent particles.',
    'Observation',
  )
  note(
    'lab',
    '§4.1.2 · fig. 5',
    'Titanium–antimony particles',
    'established the presence of',
    'a metallic Ti–Sb alloy',
    'Closer study established no unequivocal metallic alloy. One apparent match was an aggregate of separate particles.',
    'Observation',
    '',
    'Denies',
  )
  note(
    'lab',
    '§4.1.3 · fig. 6',
    study,
    'also found',
    'gold–palladium particles',
    'The researchers report a range of compositions and discuss why a familiar jewellery source fits poorly.',
    'Observation',
  )
  note(
    'lab',
    '§4.1.4',
    study,
    'also found',
    'five mercury–silver particles',
    'The compositions differed across the five particles. A single origin was not established.',
    'Observation',
  )
  note(
    'lab',
    '§4.1.5',
    study,
    'also found',
    'one uranium-bearing particle',
    'The authors favour a natural mineral explanation. A subsequent survey of the stubs detected no radioactivity.',
    'Observation',
  )
  note(
    'lab',
    '§4.1.6',
    study,
    'confirmed',
    'tungsten–cobalt metal',
    'One particle examined in the rescan was unequivocally metallic. Its major components were tungsten and cobalt.',
    'Observation',
  )
  note(
    'lab',
    'Fig. 7 · mineral analysis',
    study,
    'mapped',
    'aluminosilicates',
    'The paper maps silicon and aluminium proportions in about 74,800 particles. Exact mineral phases remain uncertain.',
    'Observation',
  )
  chapter('From dust to biography', 'INTERPRETATION · LIMITS OF THE SAMPLE')
  note(
    'lab',
    '§5 · conclusions',
    tie,
    'may carry',
    'material transferred by handling',
    'The authors discuss transfer from fingers, environmental settling and possible later contamination. The time of deposition is unknown.',
    'Interpretation',
  )
  note(
    'lab',
    '§5 · conclusions',
    study,
    'suggests possible links with',
    'industrial environments',
    'The paper proposes possible associations with specialty metals or industrial facilities. No one workplace follows from these materials.',
    'Interpretation',
  )
  note(
    'lab',
    '§5 · limits',
    tie,
    'was exposed to particles by which',
    'wearer or handler?',
    'Which traces predate the flight, and who deposited them?',
    'Question',
  )
  chapter('An investigation changes course', 'NORJAK · 1976 TO 2016')
  note(
    'case',
    'Five-year review',
    file,
    'considered',
    'over 800 suspects',
    'By the fifth anniversary the FBI says it had eliminated all but about two dozen of the people considered.',
  )
  note(
    'case',
    'Exclusions',
    file,
    'ruled out',
    'Richard McCoy',
    'The FBI excluded McCoy, citing differences from two flight attendants’ descriptions among its reasons.',
  )
  note(
    'update',
    'Announcement dated July 12, 2016',
    file,
    'had resources redirected on',
    'July 8, 2016',
    'Seattle announces the change on July 12. The effective date was four days earlier.',
  )
  note(
    'update',
    'Closing paragraph',
    file,
    'remains open to',
    'specific physical evidence',
    'The release ends active investigation and invites physical evidence concerning the money or parachutes. It names no culprit.',
  )
  return s
}

/**
 * Highway layers: named divisions over the shared consensus web and 64-bit `banks.tsv` / `highway.bin` ROM,
 * each presented with live standings or ROM-anchored entity rosters.
 */
export interface HighwayLayer {
  /** URL segment. */
  slug: string;
  /** Division name. */
  name: string;
  /** Short type tag. */
  tag: string;
  /** What this layer is, in one sentence. */
  blurb: string;
  /** Relation types that constitute the layer. */
  relations: string[];
  /** Salience band carrying these relations (1..5), when they sit in one. */
  band?: number;
  /** Backing highway.bin / banks.tsv division read by /v1/explore/highway?division=… */
  highwayDivision?: string;
  /** The standardized read: how you query this layer, exactly. */
  read: string;
  /** What this layer contributes to the web, as prose shown on the layer page. */
  contributes: string;
}

export const HIGHWAY_LAYERS: HighwayLayer[] = [
  {
    slug: 'iso',
    name: 'ISO 639 language axis',
    tag: 'language',
    blurb:
      'The language axis. Every 639-1/-2/-3 code for one language converges to a single language entity; a macrolanguage holds its members.',
    relations: ['Part1', 'Part2b', 'Part2t', 'variety of language'],
    band: 5,
    highwayDivision: 'language',
    read: '/v1/explore/highway?division=language · /v1/query/leaders?bands=5',
    contributes:
      'Fixes the language of every surface, so the same concept witnessed in two languages folds through one shared interlingual hub.',
  },
  {
    slug: 'ili',
    name: 'ILI concept anchor',
    tag: 'synset',
    blurb:
      'The Collaborative Interlingual Index. The master hub a synset is addressed by, and where every language and source converge.',
    relations: ['reference', 'lexical sense', 'synset containing lemma'],
    band: 3,
    highwayDivision: 'ili',
    read: '/v1/explore/highway?division=ili · /v1/query { topic, shape: "define", lang }',
    contributes:
      'The cross-lingual semantic hub above Tier-0 Unicode: lexical senses in every language converge on shared CILI handles (i46360, …).',
  },
  {
    slug: 'sense',
    name: 'Sense and lemma',
    tag: 'sense',
    blurb:
      'A single reading of a word, binding one surface to one concept. The layer that decides which meaning a token is carrying.',
    relations: ['lexical sense', 'reference', 'synonym', 'similar', 'antonym'],
    band: 3,
    highwayDivision: 'Synset',
    read: '/v1/explore/highway?division=Synset · /v1/query/leaders?bands=3',
    contributes:
      'Binds surface forms to distinct sense trajectories so polysemous words partition cleanly under Fiedler spectral orientation.',
  },
  {
    slug: 'pos',
    name: 'Part of speech',
    tag: 'pos',
    blurb:
      'Universal 17-bit OR-able parts of speech (`upos` in `entity.mask`) and lexical POS inventories.',
    relations: ['NOUN', 'VERB', 'ADJ', 'ADV', 'PROPN'],
    highwayDivision: 'upos',
    read: '/v1/explore/highway?division=upos — 17-bit GIN-indexed `entity.mask` UPOS bank',
    contributes:
      'Intrinsic grammatical property bits on `entity.mask` (`upos` 17@8), enabling microsecond GIN filtering and multi-POS disambiguation.',
  },
  {
    slug: 'frames',
    name: 'Frames, classes and roles',
    tag: 'frame',
    blurb:
      'Predicate-argument structure: FrameNet scenes, VerbNet classes/thematic roles, PropBank rolesets, and WordNet verb frames.',
    relations: ['vnrole', 'wnframe', 'fnframe', 'pbroleset', 'vnclass'],
    highwayDivision: 'vnrole',
    read: '/v1/explore/highway?division=vnrole · /v1/explore/highway?division=fnframe',
    contributes:
      'Turns concepts into predicate frames with typed semantic role slots (`vnrole` 6@37, `wnframe` 6@43 on `entity.mask`).',
  },
  {
    slug: 'taxonomy',
    name: 'Taxonomy',
    tag: 'is-a',
    blurb:
      'The is-a ladder and its hypernym/hyponym inverses. How a concept generalises upward and specialises downward.',
    relations: ['hypernym', 'instance_hypernym', 'hyponym', 'instance_hyponym', 'subclass of', 'instance of', 'IS_A'],
    band: 2,
    highwayDivision: 'lexfile',
    read: '/v1/query { topic, topic2, shape: "is_a" } · /v1/query/leaders?bands=2',
    contributes:
      'Lets deductive and inductive inference generalise along witnessed taxonomic chains with Glicko-2 conductance.',
  },
  {
    slug: 'definition',
    name: 'Definitional',
    tag: 'gloss',
    blurb: 'Witnessed glosses and examples, disambiguated by sense and concept anchor.',
    relations: ['definition', 'definition of the synset', 'standard definition of the synset in the ILI', 'English definition', 'example'],
    band: 1,
    read: '/v1/query { topic, shape: "define" } · /v1/query/leaders?bands=1',
    contributes:
      'Carries highest-standing definitional statements and examples directly attested by dictionaries and lexicons.',
  },
  {
    slug: 'highway-mask',
    name: '64-bit entity mask banks',
    tag: 'mask',
    blurb:
      'The 64-bit intrinsic grammatical and structural bitmask (`kind`, `upos`, `lexfile`, `deprel`, `vnrole`, `wnframe`) indexed via GIN `laplace_mask_ops`.',
    relations: ['kind', 'upos', 'lexfile', 'deprel', 'vnrole', 'wnframe'],
    highwayDivision: 'kind',
    read: '/v1/explore/highway · `entity.mask` GIN `laplace_mask_ops`',
    contributes:
      'Accelerates structural routing in shared buffers without side lookup tables or witness-origin mask pollution.',
  },
  {
    slug: 'deprel',
    name: 'Dependency relations',
    tag: 'deprel',
    blurb:
      'Universal Dependencies syntactic head/dependent relation slots (`deprel` 6@31 in `manifest/banks.tsv`).',
    relations: ['nsubj', 'obj', 'iobj', 'obl', 'advmod', 'amod', 'compound', 'conj'],
    highwayDivision: 'deprel',
    read: '/v1/explore/highway?division=deprel',
    contributes:
      'Encodes Universal Dependencies syntactic relation anchors in the highway ROM and 6-bit `deprel` mask bank.',
  },
];

export function findLayer(slug: string | undefined): HighwayLayer | undefined {
  return HIGHWAY_LAYERS.find((l) => l.slug === slug);
}

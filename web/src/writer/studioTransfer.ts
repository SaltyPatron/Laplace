// Contract for the author-only Studio /transfer response. A normal project
// detail response omits inactive turns and cannot be used to reconstruct a cut.
export type StoryEntityKind = 'Performer' | 'Setting' | 'Element' | 'Fact' | 'Group' | 'Thread'
export type TurnKind =
  | 'Dialogue'
  | 'Action'
  | 'Lyric'
  | 'MusicalCue'
  | 'StageDirection'
  | 'Thought'
  | 'DirectorNote'
  | 'ImprovBeat'
export type PropertyOwnerKind = 'Entity' | 'Session' | 'Section' | 'Project' | 'AudioCue'
export type AudioCueKind =
  | 'Score'
  | 'Song'
  | 'Leitmotif'
  | 'SoundEffect'
  | 'Ambience'
  | 'VocalTrack'
  | 'Instrument'
export interface EntityDto {
  id: string
  kind: StoryEntityKind
  name: string
  roleLabel: string
  summary: string
  voiceProfile: string
  colorHex: string
  parentEntityId?: string | null
  ontologicalType?: string
}

export interface RelationDto {
  id: string
  fromEntityId: string
  toEntityId: string
  relationType: string
  description: string
  strength: number
  isSecret: boolean
  effectiveFromOrder: number
  effectiveUntilOrder?: number | null
}

export interface SectionDto {
  id: string
  parentSectionId?: string | null
  orderIndex: number
  sectionKind: string
  title: string
  notes: string
}

export interface ParticipantDto {
  id: string
  storyEntityId: string
  name: string
  roleLabel: string
  colorHex: string
  roleInSession: string
  privateWhisper: string
  isMuted: boolean
  semanticRole?: string
}

export interface TakeDto {
  id: string
  name: string
  parentTakeId?: string | null
  forkedAfterTurnId?: string | null
  isActive: boolean
  turnCount: number
}

export interface TurnDto {
  id: string
  sceneTakeId: string
  sequenceNumber: number
  speakerEntityId?: string | null
  speakerName: string
  speakerColorHex?: string | null
  turnKind: TurnKind
  content: string
  authorUserId?: string | null
  sourceKind: string
  isHumanEdited: boolean
  metadataNote?: string | null
  createdAtUtc: string
}

export interface DeltaDto {
  id: string
  sceneSessionId: string
  sceneTakeId: string
  sessionTurnId?: string | null
  subjectEntityId: string
  deltaKind: string
  targetEntityId?: string | null
  payload: string
  orderIndex: number
}

export interface AudioCueDto {
  id: string
  kind: AudioCueKind
  title: string
  parentAudioCueId?: string | null
  sceneSessionId?: string | null
  timelineSectionId?: string | null
  linkedEntityId?: string | null
  startTick: number
  endTick: number
  keySignature: string
  tempoBpm?: number | null
  timeSignature: string
  mood: string
  instrumentation: string
  chordProgression: string
  lyricsOrCueNotes: string
  isDiegetic: boolean
  colorHex: string
}

export interface SessionDetail {
  id: string
  timelineSectionId: string
  orderIndex: number
  title: string
  settingEntityId?: string | null
  directorPrompt: string
  timeMarker: string
  activeTakeId?: string | null
  participants: ParticipantDto[]
  takes: TakeDto[]
  turns: TurnDto[]
  deltas: DeltaDto[]
  startTick: number
  endTick: number
  startLabel: string
  endLabel: string
  outcome: string
  causedBySessionId?: string | null
  parentSessionId?: string | null
}

export interface PropertyAssignmentDto {
  id: string
  contentHash: string
  isPublicCorpus?: boolean
  ownerKind: PropertyOwnerKind
  ownerId: string
  ownerName: string
  key: string
  value: string
  valueType: string
  effectiveFromTick?: number | null
  effectiveUntilTick?: number | null
  note: string
  sharedCount: number
  category: string
}

export interface StudioReview {
  id: string
  ruleKey: string
  title: string
  severity: string
  explanation: string
  suggestedFix: string
  sceneSessionId?: string | null
  storyEntityId?: string | null
  sessionTurnId?: string | null
  isDismissed: boolean
}

export interface StudioTransfer {
  reviews?: StudioReview[]
  schema: 'studio-project-v1'
  id: string
  workPackKey: string
  title: string
  premise: string
  clientWorkspaceId?: string | null
  visibility: string
  entities: EntityDto[]
  relations: RelationDto[]
  sections: SectionDto[]
  sessions: SessionDetail[]
  properties: PropertyAssignmentDto[]
  audioCues: AudioCueDto[]
}

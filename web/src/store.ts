import { create } from 'zustand';
import type { ProvenanceLine, PreflightQuoteResponse } from './api/client';
import type { ComputeEnvelopePreset, FirmwareProfile, ForwardPassProof } from './api/forwardProof';

export interface ProvenanceEntry {
  reply: string;
  effMu?: number;
  witnesses?: number;
  ordUsed?: number;
}

export interface ChatMessage {
  role: 'user' | 'assistant';
  content: string;
  provenance: ProvenanceEntry[];
  streaming?: boolean;
  error?: string;
  performance?: ChatPerformance;
  forwardProof?: ForwardPassProof;
}

export interface ChatPerformance {
  substrateMs?: number;
  elapsedMs: number;
  firstResultMs?: number;
  outputUtf8Bytes: number;
  outputCodepoints: number;
  outputWords: number;
  generatedTokens?: number;
  generatedTokensPerSecond?: number;
}

export interface QuoteGate {
  serviceId: string;
  quote?: PreflightQuoteResponse;
  message: string;
}

/** A structural read preset handed from the Home landing to the Query console. */
export interface QuerySeed {
  topic: string;
  topic2?: string;
  shape?: string;
  bands?: number[];
  relationType?: string;
}

export interface AuthProvider {
  id: string;
  displayName: string;
  loginUrl: string;
}

/** A non-browser identity the server recognised: a workload API key or the installation operator credential. */
export interface ServicePrincipal {
  kind: 'api_key' | 'operator';
  tenantId: string;
  label?: string | null;
}

export interface AuthUser {
  id: string;
  tenantId: string;
  displayName?: string | null;
  email?: string | null;
  provider?: string | null;
}

export type ReceiptTarget = { kind: 'file'; id: string } | { kind: 'turn'; id: string; session: string };

interface AppState {
  receiptTarget: ReceiptTarget | null;
  tenant: string;
  quoteId: string;
  model: string;
  firmware: FirmwareProfile;
  envelope: ComputeEnvelopePreset;
  /** Conversation session key (spec 34): server-minted on the first turn, resent on
   *  every later turn so the substrate carries the conversation — history is never
   *  resent. In-memory only; a new conversation starts a new session. */
  session: string | null;
  chatPackage: string | null;
  startPackageChat: (id: string) => void;
  messages: ChatMessage[];
  pendingQuote: QuoteGate | null;
  exploreSeedPrompt: string | null;
  querySeed: QuerySeed | null;
  authorityRevision: number;
  authReady: boolean;
  authUser: AuthUser | null;
  authProviders: AuthProvider[];
  /** The sandbox workspace this host serves an uncredentialed browser as, when configured. */
  devPrincipal: string | null;
  servicePrincipal: ServicePrincipal | null;
  setTenant: (tenant: string) => void;
  setSession: (session: string | null) => void;
  setQuoteId: (quoteId: string) => void;
  setModel: (model: string) => void;
  setFirmware: (firmware: FirmwareProfile) => void;
  setEnvelope: (envelope: ComputeEnvelopePreset) => void;
  pushMessage: (message: ChatMessage) => void;
  updateLastAssistant: (update: (m: ChatMessage) => ChatMessage) => void;
  setPendingQuote: (gate: QuoteGate | null) => void;
  setExploreSeedPrompt: (prompt: string | null) => void;
  setQuerySeed: (seed: QuerySeed | null) => void;
  setAuth: (user: AuthUser | null, providers: AuthProvider[], devPrincipal?: string | null, servicePrincipal?: ServicePrincipal | null) => void;
  clearConversation: () => void;
}

const initialTenant = localStorage.getItem('laplace.tenant') ?? 'local-dev';
function resetAuthority(state: AppState) {
  return { receiptTarget:null, authorityRevision: state.authorityRevision + 1, chatPackage:null, session: null, messages: [],
    quoteId: '', pendingQuote: null, exploreSeedPrompt: null, querySeed: null };
}

export const useAppStore = create<AppState>((set) => ({
  tenant: initialTenant,
  quoteId: '',
  model: 'laplace-converse-001',
  firmware: 'program',
  envelope: 'standard',
  session: null,
  chatPackage:null,
  messages: [],
  pendingQuote: null,
  exploreSeedPrompt: null,
  querySeed: null,
  authorityRevision: 0,
  receiptTarget: null,
  authReady: false,
  authUser: null,
  authProviders: [],
  devPrincipal: null,
  servicePrincipal: null,
  setTenant: (tenant) => {
    localStorage.setItem('laplace.tenant', tenant);
    set(state => tenant === state.tenant ? state : { tenant, ...resetAuthority(state) });
  },
  setSession: (session) => set({ session }),
  setQuoteId: (quoteId) => set({ quoteId }),
  setModel: (model) => set({ model }),
  setFirmware: (firmware) => set({ firmware }),
  setEnvelope: (envelope) => set({ envelope }),
  pushMessage: (message) => set((s) => ({ messages: [...s.messages, message] })),
  updateLastAssistant: (update) =>
    set((s) => {
      const messages = [...s.messages];
      for (let i = messages.length - 1; i >= 0; i--) {
        if (messages[i].role === 'assistant') {
          messages[i] = update(messages[i]);
          break;
        }
      }
      return { messages };
    }),
  setPendingQuote: (pendingQuote) => set({ pendingQuote }),
  setExploreSeedPrompt: (exploreSeedPrompt) => set({ exploreSeedPrompt }),
  setQuerySeed: (querySeed) => set({ querySeed }),
  setAuth: (authUser, authProviders, devPrincipal = null, servicePrincipal = null) => set((state) => {
    const tenant = authUser?.tenantId ?? servicePrincipal?.tenantId ?? devPrincipal ?? state.tenant;
    if (authUser || devPrincipal) localStorage.setItem('laplace.tenant', tenant);
    return { ...resetAuthority(state), authReady: true, authUser, authProviders, devPrincipal,
      servicePrincipal: authUser ? null : servicePrincipal, tenant };
  }),
  startPackageChat: chatPackage => set({chatPackage, messages:[], pendingQuote:null, session:null, quoteId:'', exploreSeedPrompt:null}),
  clearConversation: () => set({ messages: [], pendingQuote: null, session: null, chatPackage:null, quoteId:'' }),
}));

export function admissionScope(state: AppState) {
  // A service label is not a unique credential. Never restore another key's history.
  return JSON.stringify([state.tenant, state.authUser?.id, state.devPrincipal,
    state.servicePrincipal ? credentialScope : null, state.servicePrincipal ? state.authorityRevision : null]);
}
const credentialScope = Array.from(crypto.getRandomValues(new Uint32Array(4))).join('-');

export function asNum(value: string | number | null | undefined): number {
  return typeof value === 'number' ? value : Number(value ?? 0);
}

export function provenanceFromMetadata(lines: ProvenanceLine[] | undefined): ProvenanceEntry[] {
  return (lines ?? []).map((l) => ({
    reply: l.reply ?? '',
    effMu: asNum(l.eff_mu),
    witnesses: asNum(l.witnesses),
  }));
}

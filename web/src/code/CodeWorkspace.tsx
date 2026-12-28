import { createContext, useContext, useState, type ReactNode } from 'react';
import type { CodeCompletionResponse, CodeSearchResult } from './api';

function useWork() {
  const [prompt, setPrompt] = useState('');
  const [language, setLanguage] = useState('c');
  const [maxAttempts, setMaxAttempts] = useState('4');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [result, setResult] = useState<CodeCompletionResponse | null>(null);
  const [status, setStatus] = useState<number>();
  const [submitted, setSubmitted] = useState<{ prompt: string; language: string; maxAttempts: string }>();

  const [searchQuery, setSearchQuery] = useState('');
  const [searchPath, setSearchPath] = useState('');
  const [offset, setOffset] = useState(0);
  const [searchBusy, setSearchBusy] = useState(false);
  const [searchErr, setSearchErr] = useState<string | null>(null);
  const [searchData, setSearchData] = useState<CodeSearchResult | null>(null);

  return {
    prompt, setPrompt, language, setLanguage, maxAttempts, setMaxAttempts, busy, setBusy,
    err, setErr, result, setResult, status, setStatus, submitted, setSubmitted,
    searchQuery, setSearchQuery, searchPath, setSearchPath, offset, setOffset,
    searchBusy, setSearchBusy, searchErr, setSearchErr, searchData, setSearchData,
  };
}

const Workspace = createContext<ReturnType<typeof useWork> | null>(null);

// Above route changes, below the authority key. Pending requests finish in
// their original workspace. Nothing is written to storage or browser history.
export function CodeWorkspace({ children }: { children: ReactNode }) {
  const work = useWork();
  return <Workspace.Provider value={work}>{children}</Workspace.Provider>;
}

export function useCodeWorkspace() {
  const value = useContext(Workspace);
  if (!value) throw new Error('Code requires a workspace.');
  return value;
}

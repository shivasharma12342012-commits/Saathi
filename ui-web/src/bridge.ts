import type {HostState, ModelOption, RoutineItem} from './types';

function hostToken(): string | null {
  try {
    return new URLSearchParams(window.location.search).get('t');
  } catch {
    return null;
  }
}

export const hasNativeBridge = (): boolean => Boolean(hostToken());

export function sendToHost(type: string, payload: Record<string, unknown> = {}): void {
  const token = hostToken();
  if (!token) return;
  void fetch('/api/action', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'X-Saathi-Token': token,
    },
    body: JSON.stringify({type, ...payload}),
  }).catch(() => {});
}

export function subscribeHost(onState: (state: Partial<HostState>) => void): () => void {
  const token = hostToken();
  if (!token) return () => {};
  let active = true;
  const pull = () => {
    void fetch('/api/state', {headers: {'X-Saathi-Token': token}})
      .then((r) => (r.ok ? r.json() : null))
      .then((data) => {
        if (active && data && typeof data === 'object') onState(data as Partial<HostState>);
      })
      .catch(() => {});
  };
  pull();
  const timer = window.setInterval(pull, 2000);
  return () => {
    active = false;
    window.clearInterval(timer);
  };
}

export async function fetchProviderModels(provider: string): Promise<ModelOption[] | null> {
  const token = hostToken();
  if (!token) return null;
  try {
    const r = await fetch(`/api/models?provider=${encodeURIComponent(provider)}`, {
      headers: {'X-Saathi-Token': token},
    });
    if (!r.ok) return null;
    const data = (await r.json()) as {models?: ModelOption[]};
    return Array.isArray(data.models) ? data.models : null;
  } catch {
    return null;
  }
}

export function persistLocalRoutines(routines: RoutineItem[]): void {
  try {
    localStorage.setItem('saathi_routines', JSON.stringify(routines));
  } catch {
    // ignore storage quota
  }
}

export function loadLocalRoutines(): RoutineItem[] | null {
  try {
    const raw = localStorage.getItem('saathi_routines');
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    return Array.isArray(parsed) ? (parsed as RoutineItem[]) : null;
  } catch {
    return null;
  }
}

import type {HostState, ModelFetchResponse, RoutineItem} from './types';

function hostToken(): string | null {
  try {
    return new URLSearchParams(window.location.search).get('t');
  } catch {
    return null;
  }
}

export const hasNativeBridge = (): boolean => Boolean(hostToken());

export async function sendToHost(
  type: string,
  payload: Record<string, unknown> = {},
): Promise<{ok: boolean; error?: string}> {
  const token = hostToken();
  if (!token) return {ok: false, error: 'Desktop host is not connected.'};
  try {
    const r = await fetch('/api/action', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'X-Saathi-Token': token,
      },
      body: JSON.stringify({type, ...payload}),
    });
    const data = (await r.json().catch(() => null)) as {ok?: boolean; error?: string} | null;
    if (!r.ok || data?.ok === false) {
      return {ok: false, error: data?.error ?? `Host returned HTTP ${r.status}`};
    }
    return {ok: true};
  } catch (err) {
    return {ok: false, error: err instanceof Error ? err.message : 'Host unreachable.'};
  }
}

export function subscribeHost(
  onState: (state: Partial<HostState>) => void,
  onReachability?: (reachable: boolean) => void,
): () => void {
  const token = hostToken();
  if (!token) return () => {};
  let active = true;
  let misses = 0;
  const pull = () => {
    void fetch('/api/state', {headers: {'X-Saathi-Token': token}})
      .then((r) => (r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))))
      .then((data) => {
        if (!active) return;
        misses = 0;
        onReachability?.(true);
        if (data && typeof data === 'object') onState(data as Partial<HostState>);
      })
      .catch(() => {
        if (!active) return;
        misses += 1;
        if (misses >= 2) onReachability?.(false);
      });
  };
  pull();
  const timer = window.setInterval(pull, 2000);
  return () => {
    active = false;
    window.clearInterval(timer);
  };
}

export async function fetchProviderModels(
  provider: string,
  refresh = false,
): Promise<ModelFetchResponse | null> {
  const token = hostToken();
  if (!token) return null;
  try {
    const qs = `provider=${encodeURIComponent(provider)}${refresh ? '&refresh=1' : ''}`;
    const r = await fetch(`/api/models?${qs}`, {
      headers: {'X-Saathi-Token': token},
    });
    if (!r.ok) return null;
    const data = (await r.json()) as Partial<ModelFetchResponse>;
    if (!Array.isArray(data.models)) return null;
    return {
      provider: data.provider ?? provider,
      models: data.models,
      source: data.source ?? 'curated',
      warning: data.warning ?? null,
    };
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

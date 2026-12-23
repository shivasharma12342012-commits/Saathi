export type InputMode = 'dry-run' | 'background' | 'drive' | 'guide';
export type SpeedPreset = 'turbo' | 'balanced' | 'precision';

export interface RoutineItem {
  id: string;
  name: string;
  prompt: string;
  preset: SpeedPreset;
  mode: InputMode;
  description: string;
}

export interface StepTiming {
  id: string;
  line: string;
  text: string;
  via: string;
  ok: boolean;
  see: number;
  send: number;
  think: number;
  act: number;
  app: number;
  check: number;
}

export interface TaskItem {
  id: string;
  title: string;
  state: string;
  mode: string;
  durationS: number;
  startedAt: string;
  steps: StepTiming[];
}

export interface HostState {
  connected: boolean;
  statusText: string;
  brainNote?: string | null;
  lastProblem?: string | null;
  answer?: string | null;
  answerIsProblem?: boolean;
  mode: InputMode;
  preset: SpeedPreset;
  provider: string;
  model: string;
  speechModel: string;
  activeStt?: string;
  effectiveMaxFrameWidth?: number;
  voiceLocal: boolean;
  voiceLanguage: string;
  voiceOn: boolean;
  driveConsent: boolean;
  confirmRisky: boolean;
  captureMode: 'screen' | 'app';
  privateApp: string;
  memoryEnabled: boolean;
  appNotesEnabled: boolean;
  showBuddy: boolean;
  followCursor?: boolean;
  cursorSkin?: 'bibata' | 'saathi';
  cursorSpeed?: 'slow' | 'normal' | 'fast';
  smoothCursor?: boolean;
  drawingOn: boolean;
  micAvailable: boolean;
  savedKeys: Record<string, boolean>;
  sendingText: string;
  talkShortcut: string;
  openShortcut: string;
  routines: RoutineItem[];
  tasks: TaskItem[];
  theme: 'dark' | 'light';
}

export const PROVIDERS = [
  {name: 'Groq', vendor: 'groq', keyAccount: 'GROQ_API_KEY', defaultModel: 'meta-llama/llama-4-scout-17b-16e-instruct', note: 'Fast vision planning and Whisper hearing with one key.'},
  {name: 'OpenRouter', vendor: 'openrouter', keyAccount: 'OPENROUTER_API_KEY', defaultModel: 'anthropic/claude-haiku-5.5', note: 'Single key for multiple vision model families.'},
  {name: 'OpenAI', vendor: 'openai', keyAccount: 'OPENAI_API_KEY', defaultModel: 'gpt-6-luna', note: 'OpenAI Responses API models.'},
  {name: 'Anthropic', vendor: 'anthropic', keyAccount: 'ANTHROPIC_API_KEY', defaultModel: 'claude-haiku-5-5', note: 'Claude vision models.'},
  {name: 'Gemini', vendor: 'gemini', keyAccount: 'GEMINI_API_KEY', defaultModel: 'gemini-3.1-flash-lite', note: 'Google Gemini models and live audio.'},
  {name: 'DeepSeek', vendor: 'deepseek', keyAccount: 'DEEPSEEK_API_KEY', defaultModel: 'deepseek-flash', note: 'DeepSeek vision models.'},
  {name: 'Local', vendor: 'ollama', keyAccount: null, defaultModel: 'qwen3-vl:4b-instruct', note: 'Runs locally through Ollama with no key.'},
  {name: 'Demo', vendor: 'fake', keyAccount: null, defaultModel: 'demo', note: 'Scripted dry-run sandbox with no key or capture.'},
] as const;

export interface ModelOption {
  id: string;
  label: string;
}

export interface ModelFetchResponse {
  provider: string;
  models: ModelOption[];
  source: string;
  warning?: string | null;
}

export const CURATED_MODELS: Record<string, ModelOption[]> = {
  Groq: [
    {id: 'meta-llama/llama-4-scout-17b-16e-instruct', label: 'Llama 4 Scout 17B Vision (recommended, fast)'},
    {id: 'meta-llama/llama-4-maverick-17b-128e-instruct', label: 'Llama 4 Maverick 17B Vision'},
    {id: 'qwen/qwen3.8-27b', label: 'Qwen 3.8 27B Vision (low free-tier TPM)'},
  ],
  OpenRouter: [
    {id: 'anthropic/claude-haiku-5.5', label: 'Claude Haiku 5.5 (fast)'},
    {id: 'google/gemini-3.1-flash-lite', label: 'Gemini 3.1 Flash Lite'},
    {id: 'openai/gpt-6-luna', label: 'GPT-6 Luna'},
    {id: 'meta-llama/llama-4-scout', label: 'Llama 4 Scout Vision'},
    {id: 'qwen/qwen2.5-vl-72b-instruct', label: 'Qwen 2.5 VL 72B'},
    {id: 'anthropic/claude-sonnet-4.5', label: 'Claude Sonnet 4.5'},
  ],
  OpenAI: [
    {id: 'gpt-6-luna', label: 'GPT-6 Luna'},
    {id: 'gpt-5.4-mini', label: 'GPT-5.4 Mini'},
    {id: 'gpt-5.4', label: 'GPT-5.4'},
    {id: 'gpt-4.1-mini', label: 'GPT-4.1 Mini'},
    {id: 'gpt-4o-mini', label: 'GPT-4o Mini'},
    {id: 'gpt-4o', label: 'GPT-4o'},
  ],
  Anthropic: [
    {id: 'claude-haiku-5-5', label: 'Claude Haiku 5.5'},
    {id: 'claude-sonnet-4-5', label: 'Claude Sonnet 4.5'},
    {id: 'claude-3-5-sonnet-latest', label: 'Claude 3.5 Sonnet'},
    {id: 'claude-3-5-haiku-latest', label: 'Claude 3.5 Haiku'},
  ],
  Gemini: [
    {id: 'gemini-3.1-flash-lite', label: 'Gemini 3.1 Flash Lite'},
    {id: 'gemini-2.5-flash', label: 'Gemini 2.5 Flash'},
    {id: 'gemini-2.5-pro', label: 'Gemini 2.5 Pro'},
    {id: 'gemini-2.0-flash', label: 'Gemini 2.0 Flash'},
  ],
  DeepSeek: [
    {id: 'deepseek-flash', label: 'DeepSeek Flash (vision)'},
    {id: 'deepseek-chat', label: 'DeepSeek Chat'},
  ],
  Local: [
    {id: 'qwen3.5:4b', label: 'Qwen 3.5 4B (Ollama)'},
    {id: 'qwen3-vl:4b-instruct', label: 'Qwen 3 VL 4B Instruct (Ollama)'},
    {id: 'qwen2.5vl:7b', label: 'Qwen 2.5 VL 7B (Ollama)'},
    {id: 'llama3.2-vision:11b', label: 'Llama 3.2 Vision 11B (Ollama)'},
    {id: 'llava:7b', label: 'LLaVA 7B (Ollama)'},
  ],
  ChatGPT: [
    {id: 'default', label: 'Codex CLI default'},
    {id: 'o4-mini', label: 'o4-mini'},
    {id: 'gpt-5', label: 'GPT-5'},
  ],
  Demo: [{id: 'demo', label: 'Scripted demo (offline, dry-run only)'}],
};

export const STT_OPTIONS = [
  {spec: '', label: 'Automatic (follows provider / OpenAI)', keyAccount: null},
  {spec: 'groq:whisper-large-v3-turbo', label: 'Groq — Whisper Large v3 Turbo', keyAccount: 'GROQ_API_KEY'},
  {spec: 'groq:whisper-large-v3', label: 'Groq — Whisper Large v3', keyAccount: 'GROQ_API_KEY'},
  {spec: 'openai:gpt-4o-mini-transcribe', label: 'OpenAI — GPT-4o Mini Transcribe', keyAccount: 'OPENAI_API_KEY'},
  {spec: 'gemini:gemini-3.5-flash-lite', label: 'Gemini — 3.5 Flash Lite', keyAccount: 'GEMINI_API_KEY'},
] as const;

export const LANGUAGES = [
  {code: '', label: 'Detect automatically'},
  {code: 'en', label: 'English'},
  {code: 'hi', label: 'Hindi / Hinglish'},
  {code: 'es', label: 'Spanish'},
  {code: 'fr', label: 'French'},
  {code: 'de', label: 'German'},
  {code: 'pt', label: 'Portuguese'},
  {code: 'ja', label: 'Japanese'},
  {code: 'ko', label: 'Korean'},
  {code: 'zh', label: 'Chinese'},
] as const;

export const DEFAULT_STATE: HostState = {
  connected: false,
  statusText: 'Preview mode (desktop host offline)',
  mode: 'background',
  preset: 'balanced',
  provider: 'Groq',
  model: 'meta-llama/llama-4-scout-17b-16e-instruct',
  speechModel: 'groq:whisper-large-v3-turbo',
  activeStt: 'groq:whisper-large-v3-turbo',
  effectiveMaxFrameWidth: 960,
  voiceLocal: false,
  voiceLanguage: '',
  voiceOn: false,
  driveConsent: false,
  confirmRisky: true,
  captureMode: 'screen',
  privateApp: '',
  memoryEnabled: true,
  appNotesEnabled: true,
  showBuddy: true,
  followCursor: false,
  cursorSkin: 'bibata',
  cursorSpeed: 'normal',
  smoothCursor: true,
  drawingOn: true,
  micAvailable: false,
  savedKeys: {},
  sendingText: 'Configure a provider key or choose Demo to start locally.',
  talkShortcut: 'Ctrl+Space',
  openShortcut: 'Ctrl+Shift+Space',
  theme: 'dark',
  routines: [
    {
      id: 'morning-focus',
      name: 'Focus workspace',
      prompt: 'Snap the editor left and open notes on the right.',
      preset: 'turbo',
      mode: 'background',
      description: 'Arrange apps side by side without touching your pointer.',
    },
    {
      id: 'inbox-triage',
      name: 'Inbox review',
      prompt: 'Open mail and list unread threads that need a reply today.',
      preset: 'balanced',
      mode: 'guide',
      description: 'Guides you through urgent messages with callouts.',
    },
  ],
  tasks: [],
};

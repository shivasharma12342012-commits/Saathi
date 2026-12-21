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
  mode: InputMode;
  preset: SpeedPreset;
  provider: string;
  model: string;
  speechModel: string;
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

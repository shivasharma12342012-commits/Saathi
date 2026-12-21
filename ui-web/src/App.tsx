import {useEffect, useMemo, useState, type ReactNode} from 'react';
import {
  Activity,
  Cpu,
  History,
  Keyboard,
  Layers,
  Mic,
  Moon,
  Play,
  Plus,
  Send,
  Shield,
  Sun,
  Trash2,
  Copy,
} from 'lucide-react';
import {Badge} from '@astryxdesign/core/Badge';
import {Button} from '@astryxdesign/core/Button';
import {Card} from '@astryxdesign/core/Card';
import {Divider} from '@astryxdesign/core/Divider';
import {Heading} from '@astryxdesign/core/Heading';
import {Grid} from '@astryxdesign/core/Grid';
import {HStack, Layout, LayoutContent, LayoutPanel, VStack} from '@astryxdesign/core/Layout';
import {List, ListItem} from '@astryxdesign/core/List';
import {Selector} from '@astryxdesign/core/Selector';
import {StatusDot} from '@astryxdesign/core/StatusDot';
import {Switch} from '@astryxdesign/core/Switch';
import {Text} from '@astryxdesign/core/Text';
import {TextInput} from '@astryxdesign/core/TextInput';
import {SaathiMark} from './components/SaathiMark';
import {SixClockChart} from './components/SixClockChart';
import {hasNativeBridge, loadLocalRoutines, persistLocalRoutines, sendToHost, subscribeHost} from './bridge';
import {
  DEFAULT_STATE,
  LANGUAGES,
  PROVIDERS,
  STT_OPTIONS,
  type HostState,
  type InputMode,
  type RoutineItem,
  type SpeedPreset,
} from './types';

type Section = 'overview' | 'models' | 'voice' | 'routines' | 'activity' | 'privacy' | 'setup';

const NAV: {id: Section; label: string; icon: ReactNode}[] = [
  {id: 'overview', label: 'Overview', icon: <Activity size={16} strokeWidth={1.5} />},
  {id: 'models', label: 'Models and keys', icon: <Cpu size={16} strokeWidth={1.5} />},
  {id: 'voice', label: 'Voice and hearing', icon: <Mic size={16} strokeWidth={1.5} />},
  {id: 'routines', label: 'Routines', icon: <Layers size={16} strokeWidth={1.5} />},
  {id: 'activity', label: 'Activity', icon: <History size={16} strokeWidth={1.5} />},
  {id: 'privacy', label: 'Safety and privacy', icon: <Shield size={16} strokeWidth={1.5} />},
  {id: 'setup', label: 'Setup and shortcuts', icon: <Keyboard size={16} strokeWidth={1.5} />},
];

const MODE_OPTIONS = [
  {value: 'dry-run', label: 'Dry-run (plan only)'},
  {value: 'background', label: 'Background (keep pointer free)'},
  {value: 'drive', label: 'Drive (mouse and keyboard)'},
  {value: 'guide', label: 'Guide (annotations only)'},
];

const PRESET_OPTIONS = [
  {value: 'turbo', label: 'Turbo (960 px, fastest)'},
  {value: 'balanced', label: 'Balanced (1280 px)'},
  {value: 'precision', label: 'Precision (1920 px, crisp)'},
];

export default function App() {
  const [section, setSection] = useState<Section>('overview');
  const [state, setState] = useState<HostState>(() => {
    const local = loadLocalRoutines();
    return local ? {...DEFAULT_STATE, routines: local} : DEFAULT_STATE;
  });
  const [taskText, setTaskText] = useState('');
  const [keyInput, setKeyInput] = useState('');
  const [sttKeyInput, setSttKeyInput] = useState('');
  const [newRoutineName, setNewRoutineName] = useState('');
  const [newRoutinePrompt, setNewRoutinePrompt] = useState('');
  const [newRoutinePreset, setNewRoutinePreset] = useState<SpeedPreset>('balanced');
  const [newRoutineMode, setNewRoutineMode] = useState<InputMode>('background');
  const [notice, setNotice] = useState<string | null>(null);
  const [activityFilter, setActivityFilter] = useState('');

  useEffect(() => {
    document.documentElement.setAttribute('data-color-scheme', state.theme);
  }, [state.theme]);

  useEffect(() => {
    return subscribeHost((patch) => {
      setState((prev) => ({...prev, ...patch}));
    });
  }, []);

  const flash = (msg: string) => {
    setNotice(msg);
    window.setTimeout(() => setNotice((curr) => (curr === msg ? null : curr)), 2600);
  };

  const update = (patch: Partial<HostState>, hostType = 'update') => {
    setState((prev) => ({...prev, ...patch}));
    sendToHost(hostType, patch as Record<string, unknown>);
  };

  const providerMeta = useMemo(
    () => PROVIDERS.find((p) => p.name.toLowerCase() === state.provider.toLowerCase()) ?? PROVIDERS[0],
    [state.provider],
  );

  const sttMeta = useMemo(
    () => STT_OPTIONS.find((o) => o.spec.toLowerCase() === state.speechModel.toLowerCase()) ?? STT_OPTIONS[0],
    [state.speechModel],
  );

  const allSteps = useMemo(() => state.tasks.flatMap((t) => t.steps), [state.tasks]);
  const medianMs = useMemo(() => {
    if (!allSteps.length) return null;
    const totals = allSteps
      .map((s) => s.see + s.send + s.think + s.act + s.app + s.check)
      .sort((a, b) => a - b);
    return Math.round(totals[Math.floor(totals.length / 2)]);
  }, [allSteps]);

  const completedTasks = useMemo(() => state.tasks.filter((t) => t.state === 'done').length, [state.tasks]);
  const instantCount = useMemo(
    () => allSteps.filter((s) => s.via === 'instant' || s.think === 0).length,
    [allSteps],
  );

  const filteredTasks = useMemo(() => {
    const q = activityFilter.trim().toLowerCase();
    if (!q) return state.tasks;
    return state.tasks.filter((t) => t.title.toLowerCase().includes(q) || t.mode.toLowerCase().includes(q));
  }, [state.tasks, activityFilter]);

  const runTask = () => {
    const q = taskText.trim();
    if (!q) return;
    setTaskText('');
    if (hasNativeBridge()) {
      sendToHost('ask', {text: q});
      flash('Request sent to Saathi');
    } else {
      flash('Desktop host offline — run Saathi.cmd to execute requests');
    }
  };

  const saveKey = (account: string, value: string, clear: () => void) => {
    const trimmed = value.trim();
    if (!trimmed) return;
    clear();
    setState((prev) => ({...prev, savedKeys: {...prev.savedKeys, [account]: true}}));
    sendToHost('saveKey', {account, value: trimmed});
    flash(hasNativeBridge() ? `${account} saved in Credential Manager` : `${account} noted (connect host to store securely)`);
  };

  const deleteKey = (account: string) => {
    setState((prev) => ({...prev, savedKeys: {...prev.savedKeys, [account]: false}}));
    sendToHost('deleteKey', {account});
    flash(`${account} removed`);
  };

  const addRoutine = () => {
    const name = newRoutineName.trim();
    const prompt = newRoutinePrompt.trim();
    if (!name || !prompt) return;
    const item: RoutineItem = {
      id: name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '') || `routine-${Date.now()}`,
      name,
      prompt,
      preset: newRoutinePreset,
      mode: newRoutineMode,
      description: `${newRoutinePreset} preset, ${newRoutineMode} mode`,
    };
    const next = [...state.routines.filter((r) => r.id !== item.id), item];
    setState((prev) => ({...prev, routines: next}));
    persistLocalRoutines(next);
    sendToHost('saveRoutine', {routine: item});
    setNewRoutineName('');
    setNewRoutinePrompt('');
    flash(`Saved routine ${name}`);
  };

  const removeRoutine = (id: string) => {
    const next = state.routines.filter((r) => r.id !== id);
    setState((prev) => ({...prev, routines: next}));
    persistLocalRoutines(next);
    sendToHost('deleteRoutine', {id});
  };

  const sidebar = (
    <LayoutPanel width={248} padding={4} label="Navigation" role="navigation">
      <div className="saathi-sidebar-border" style={{height: '100%', padding: 16, borderRadius: 12}}>
        <VStack gap={5} height="100%" justify="between">
          <VStack gap={5}>
            <HStack gap={3} align="center" justify="between">
              <HStack gap={2} align="center">
                <SaathiMark size={22} />
                <Text type="large" weight="semibold">
                  Saathi
                </Text>
              </HStack>
              <Button
                label={state.theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
                variant="ghost"
                size="sm"
                isIconOnly
                icon={state.theme === 'dark' ? <Sun size={16} strokeWidth={1.5} /> : <Moon size={16} strokeWidth={1.5} />}
                onClick={() => update({theme: state.theme === 'dark' ? 'light' : 'dark'})}
              />
            </HStack>

            <List>
              {NAV.map((item) => (
                <ListItem
                  key={item.id}
                  label={item.label}
                  startContent={item.icon}
                  isSelected={section === item.id}
                  onClick={() => setSection(item.id)}
                />
              ))}
            </List>
          </VStack>

          <VStack gap={2}>
            <Divider />
            <HStack gap={2} align="center">
              <StatusDot
                variant={state.connected ? 'success' : 'neutral'}
                label={state.statusText}
              />
              <Text type="supporting" color="secondary" maxLines={1}>
                {state.connected ? 'Host connected' : 'Standalone preview'}
              </Text>
            </HStack>
            <Text type="supporting" color="disabled">
              <span className="saathi-kbd">Esc ×2</span> stops all actions
            </Text>
          </VStack>
        </VStack>
      </div>
    </LayoutPanel>
  );

  const main = (
    <LayoutContent padding={6}>
      <VStack gap={6} width="100%">
        {notice && (
          <HStack justify="end">
            <Badge label={notice} variant="info" />
          </HStack>
        )}

        {section === 'overview' && (
          <VStack gap={6}>
            <HStack justify="between" align="end" wrap="wrap" gap={4}>
              <VStack gap={1}>
                <Heading level={2} weight="medium">
                  Overview
                </Heading>
                <Text type="supporting" color="secondary">
                  {state.provider} · {state.model} · {state.mode} mode
                </Text>
              </VStack>
              <Selector
                label="Speed preset"
                options={[...PRESET_OPTIONS]}
                value={state.preset}
                onChange={(val) => val && update({preset: val as SpeedPreset})}
                width={220}
              />
            </HStack>

            <Card padding={4}>
              <HStack gap={3} align="end">
                <div style={{flex: 1}}>
                  <TextInput
                    label="Ask Saathi"
                    isLabelHidden
                    placeholder="Type a request or instant command, such as snap left or open notes"
                    value={taskText}
                    onChange={(v) => setTaskText(v)}
                    onEnter={runTask}
                    width="100%"
                  />
                </div>
                <Button
                  label="Send"
                  variant="primary"
                  icon={<Send size={15} strokeWidth={1.5} />}
                  onClick={runTask}
                />
              </HStack>
            </Card>

            <Grid columns={{minWidth: 180}} gap={4}>
              <Card padding={4}>
                <VStack gap={1}>
                  <Text type="supporting" color="secondary">
                    Median action
                  </Text>
                  <Heading level={3} weight="medium">
                    <Text type="inherit" hasTabularNumbers>
                      {medianMs !== null ? `${medianMs} ms` : '—'}
                    </Text>
                  </Heading>
                  <Text type="supporting" color="disabled">
                    across {allSteps.length} steps
                  </Text>
                </VStack>
              </Card>
              <Card padding={4}>
                <VStack gap={1}>
                  <Text type="supporting" color="secondary">
                    Completed tasks
                  </Text>
                  <Heading level={3} weight="medium">
                    <Text type="inherit" hasTabularNumbers>
                      {completedTasks}
                    </Text>
                  </Heading>
                  <Text type="supporting" color="disabled">
                    of {state.tasks.length} recorded
                  </Text>
                </VStack>
              </Card>
              <Card padding={4}>
                <VStack gap={1}>
                  <Text type="supporting" color="secondary">
                    Zero-LLM hits
                  </Text>
                  <Heading level={3} weight="medium">
                    <Text type="inherit" hasTabularNumbers>
                      {instantCount}
                    </Text>
                  </Heading>
                  <Text type="supporting" color="disabled">
                    instant local commands
                  </Text>
                </VStack>
              </Card>
              <Card padding={4}>
                <VStack gap={1}>
                  <Text type="supporting" color="secondary">
                    Saved routines
                  </Text>
                  <Heading level={3} weight="medium">
                    <Text type="inherit" hasTabularNumbers>
                      {state.routines.length}
                    </Text>
                  </Heading>
                  <Text type="supporting" color="disabled">
                    ready to run
                  </Text>
                </VStack>
              </Card>
            </Grid>

            <SixClockChart steps={allSteps} />
          </VStack>
        )}

        {section === 'models' && (
          <VStack gap={5}>
            <VStack gap={1}>
              <Heading level={2} weight="medium">
                Models and keys
              </Heading>
              <Text type="supporting" color="secondary">
                Choose the planner model and store API keys in Windows Credential Manager
              </Text>
            </VStack>
            <Card padding={5}>
              <VStack gap={4}>
                <Selector
                  label="Provider"
                  options={PROVIDERS.map((p) => ({value: p.name, label: p.name, description: p.note}))}
                  value={state.provider}
                  onChange={(name) => {
                    if (!name) return;
                    const found = PROVIDERS.find((p) => p.name === name);
                    update({provider: name, model: found?.defaultModel ?? state.model});
                  }}
                  width={320}
                />
                <TextInput
                  label="Model ID"
                  value={state.model}
                  onChange={(v) => update({model: v})}
                  description={providerMeta.note}
                  width={420}
                />
                {providerMeta.keyAccount && (
                  <>
                    <Divider />
                    <HStack justify="between" align="center" wrap="wrap" gap={2}>
                      <Text type="body" weight="medium">
                        {providerMeta.keyAccount}
                      </Text>
                      <HStack gap={2} align="center">
                        <StatusDot
                          variant={state.savedKeys[providerMeta.keyAccount] ? 'success' : 'warning'}
                          label={state.savedKeys[providerMeta.keyAccount] ? 'Saved' : 'Not saved'}
                        />
                        <Text type="supporting" color="secondary">
                          {state.savedKeys[providerMeta.keyAccount]
                            ? 'Saved in Windows Credential Manager'
                            : 'Not saved yet'}
                        </Text>
                      </HStack>
                    </HStack>
                    <HStack gap={3} align="end" wrap="wrap">
                      <TextInput
                        label="API key"
                        type="password"
                        placeholder="Paste key to save securely"
                        value={keyInput}
                        onChange={(v) => setKeyInput(v)}
                        width={360}
                      />
                      <Button
                        label="Save key"
                        variant="primary"
                        onClick={() => saveKey(providerMeta.keyAccount!, keyInput, () => setKeyInput(''))}
                      />
                      {state.savedKeys[providerMeta.keyAccount] && (
                        <Button
                          label="Remove"
                          variant="destructive"
                          onClick={() => deleteKey(providerMeta.keyAccount!)}
                        />
                      )}
                    </HStack>
                  </>
                )}
              </VStack>
            </Card>
          </VStack>
        )}

        {section === 'voice' && (
          <VStack gap={5}>
            <VStack gap={1}>
              <Heading level={2} weight="medium">
                Voice and hearing
              </Heading>
              <Text type="supporting" color="secondary">
                Configure speech-to-text hearing, spoken language, and reply voices
              </Text>
            </VStack>
            <Card padding={5}>
              <VStack gap={4}>
                <Switch
                  label="Keep voice on this PC"
                  description="Use a local Whisper server on 127.0.0.1 instead of cloud speech-to-text"
                  value={state.voiceLocal}
                  onChange={(v) => update({voiceLocal: v})}
                />
                <Selector
                  label="Hearing model (speech-to-text)"
                  options={STT_OPTIONS.map((o) => ({value: o.spec, label: o.label}))}
                  value={state.speechModel}
                  isDisabled={state.voiceLocal}
                  onChange={(v) => update({speechModel: v ?? ''})}
                  width={360}
                />
                {!state.voiceLocal && sttMeta.keyAccount && (
                  <VStack gap={3}>
                    <HStack gap={2} align="center">
                      <StatusDot
                        variant={state.savedKeys[sttMeta.keyAccount] ? 'success' : 'warning'}
                        label={state.savedKeys[sttMeta.keyAccount] ? 'Saved' : 'Not saved'}
                      />
                      <Text type="supporting" color="secondary">
                        {sttMeta.keyAccount} —{' '}
                        {state.savedKeys[sttMeta.keyAccount]
                          ? 'saved and shared with matching model provider'
                          : 'required for this hearing model'}
                      </Text>
                    </HStack>
                    <HStack gap={3} align="end" wrap="wrap">
                      <TextInput
                        label="Hearing API key"
                        type="password"
                        placeholder={`Paste ${sttMeta.keyAccount}`}
                        value={sttKeyInput}
                        onChange={(v) => setSttKeyInput(v)}
                        width={360}
                      />
                      <Button
                        label="Save key"
                        variant="primary"
                        onClick={() => saveKey(sttMeta.keyAccount!, sttKeyInput, () => setSttKeyInput(''))}
                      />
                    </HStack>
                  </VStack>
                )}
                <Divider />
                <Selector
                  label="Spoken language"
                  options={LANGUAGES.map((l) => ({value: l.code, label: l.label}))}
                  value={state.voiceLanguage}
                  onChange={(v) => update({voiceLanguage: v ?? ''})}
                  width={260}
                />
                <Switch
                  label="Speak replies aloud"
                  description="Uses Windows offline speech voices by default"
                  value={state.voiceOn}
                  onChange={(v) => update({voiceOn: v})}
                />
                <HStack>
                  <Button
                    label="Play test reply"
                    variant="secondary"
                    onClick={() => {
                      sendToHost('testVoice');
                      flash(hasNativeBridge() ? 'Playing test reply' : 'Connect desktop host to test voice');
                    }}
                  />
                </HStack>
              </VStack>
            </Card>
          </VStack>
        )}

        {section === 'routines' && (
          <VStack gap={5}>
            <VStack gap={1}>
              <Heading level={2} weight="medium">
                Routines
              </Heading>
              <Text type="supporting" color="secondary">
                Save repeatable desktop workflows and run them in one click or with saathi routine
              </Text>
            </VStack>

            <Card padding={5}>
              <VStack gap={4}>
                <Heading level={4} weight="medium">
                  New routine
                </Heading>
                <Grid columns={{minWidth: 220}} gap={3}>
                  <TextInput
                    label="Name"
                    placeholder="Morning focus"
                    value={newRoutineName}
                    onChange={(v) => setNewRoutineName(v)}
                  />
                  <Selector
                    label="Preset"
                    options={[...PRESET_OPTIONS]}
                    value={newRoutinePreset}
                    onChange={(v) => v && setNewRoutinePreset(v as SpeedPreset)}
                  />
                  <Selector
                    label="Mode"
                    options={[...MODE_OPTIONS]}
                    value={newRoutineMode}
                    onChange={(v) => v && setNewRoutineMode(v as InputMode)}
                  />
                </Grid>
                <TextInput
                  label="Instructions"
                  placeholder="Describe the steps Saathi should carry out"
                  value={newRoutinePrompt}
                  onChange={(v) => setNewRoutinePrompt(v)}
                  width="100%"
                />
                <HStack>
                  <Button
                    label="Save routine"
                    variant="primary"
                    icon={<Plus size={15} strokeWidth={1.5} />}
                    onClick={addRoutine}
                  />
                </HStack>
              </VStack>
            </Card>

            <VStack gap={3}>
              {state.routines.map((r) => (
                <Card key={r.id} padding={4}>
                  <HStack justify="between" align="center" gap={4} wrap="wrap">
                    <VStack gap={1}>
                      <HStack gap={2} align="center">
                        <Text type="body" weight="semibold">
                          {r.name}
                        </Text>
                        <Badge label={r.preset} variant="neutral" />
                        <Badge label={r.mode} variant="neutral" />
                      </HStack>
                      <Text type="supporting" color="secondary">
                        {r.prompt}
                      </Text>
                    </VStack>
                    <HStack gap={2}>
                      <Button
                        label="Run"
                        variant="secondary"
                        size="sm"
                        icon={<Play size={14} strokeWidth={1.5} />}
                        onClick={() => {
                          sendToHost('runRoutine', {routine: r});
                          flash(hasNativeBridge() ? `Running ${r.name}` : 'Desktop host offline');
                        }}
                      />
                      <Button
                        label={`Delete ${r.name}`}
                        variant="ghost"
                        size="sm"
                        isIconOnly
                        icon={<Trash2 size={14} strokeWidth={1.5} />}
                        onClick={() => removeRoutine(r.id)}
                      />
                    </HStack>
                  </HStack>
                </Card>
              ))}
            </VStack>
          </VStack>
        )}

        {section === 'activity' && (
          <VStack gap={5}>
            <HStack justify="between" align="end" wrap="wrap" gap={3}>
              <VStack gap={1}>
                <Heading level={2} weight="medium">
                  Activity
                </Heading>
                <Text type="supporting" color="secondary">
                  Recent tasks, action journal, and timing breakdown
                </Text>
              </VStack>
              <TextInput
                label="Filter tasks"
                isLabelHidden
                placeholder="Filter by title or mode"
                value={activityFilter}
                onChange={(v) => setActivityFilter(v)}
                width={260}
              />
            </HStack>
            <Card padding={4}>
              {filteredTasks.length === 0 ? (
                <Text type="supporting" color="secondary">
                  No tasks match yet. Run a request from Overview or hold {state.talkShortcut} to talk.
                </Text>
              ) : (
                <table className="saathi-table">
                  <thead>
                    <tr>
                      <th>Task</th>
                      <th>Mode</th>
                      <th>State</th>
                      <th className="saathi-num">Steps</th>
                      <th className="saathi-num">Duration</th>
                    </tr>
                  </thead>
                  <tbody>
                    {filteredTasks.map((t) => (
                      <tr key={t.id} className="saathi-row-hover">
                        <td>{t.title}</td>
                        <td>{t.mode}</td>
                        <td>
                          <Badge
                            label={t.state}
                            variant={t.state === 'done' ? 'success' : t.state === 'stopped' ? 'warning' : 'neutral'}
                          />
                        </td>
                        <td className="saathi-num">{t.steps.length}</td>
                        <td className="saathi-num">{t.durationS.toFixed(1)} s</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              )}
            </Card>
          </VStack>
        )}

        {section === 'privacy' && (
          <VStack gap={5}>
            <VStack gap={1}>
              <Heading level={2} weight="medium">
                Safety and privacy
              </Heading>
              <Text type="supporting" color="secondary">
                Decide how Saathi acts, what leaves this PC, and when to ask first
              </Text>
            </VStack>
            <Card padding={5}>
              <VStack gap={4}>
                <Selector
                  label="Input mode"
                  options={[...MODE_OPTIONS]}
                  value={state.mode}
                  onChange={(v) => v && update({mode: v as InputMode})}
                  width={320}
                />
                <Switch
                  label="Ask before sending, deleting, paying, or entering passwords"
                  value={state.confirmRisky}
                  onChange={(v) => update({confirmRisky: v})}
                />
                <Switch
                  label="Allow Drive mode (real mouse and keyboard via SendInput)"
                  value={state.driveConsent}
                  onChange={(v) => update({driveConsent: v})}
                />
                <Switch
                  label="Show on-screen companion"
                  value={state.showBuddy}
                  onChange={(v) => update({showBuddy: v})}
                />
                <Switch
                  label="Allow guide drawings and callouts on screen"
                  value={state.drawingOn}
                  onChange={(v) => update({drawingOn: v})}
                />
                <Divider />
                <Switch
                  label="Keep local task memory"
                  description="Stores recent tasks and stated preferences locally in ~/.saathi"
                  value={state.memoryEnabled}
                  onChange={(v) => update({memoryEnabled: v})}
                />
                <Switch
                  label="Use per-app notes"
                  description="Sends app-specific instructions only when working in that app"
                  value={state.appNotesEnabled}
                  onChange={(v) => update({appNotesEnabled: v})}
                />
                <Text type="supporting" color="secondary">
                  {state.sendingText}
                </Text>
              </VStack>
            </Card>
          </VStack>
        )}

        {section === 'setup' && (
          <VStack gap={5}>
            <VStack gap={1}>
              <Heading level={2} weight="medium">
                Setup and shortcuts
              </Heading>
              <Text type="supporting" color="secondary">
                Global shortcuts, readiness status, and diagnostics
              </Text>
            </VStack>
            <Card padding={5}>
              <VStack gap={4}>
                <HStack justify="between" align="center">
                  <Text type="body">Push to talk</Text>
                  <span className="saathi-kbd">{state.talkShortcut}</span>
                </HStack>
                <HStack justify="between" align="center">
                  <Text type="body">Open quick popover</Text>
                  <span className="saathi-kbd">{state.openShortcut}</span>
                </HStack>
                <HStack justify="between" align="center">
                  <Text type="body">Clear drawings</Text>
                  <span className="saathi-kbd">Esc</span>
                </HStack>
                <HStack justify="between" align="center">
                  <Text type="body">Stop all actions immediately</Text>
                  <span className="saathi-kbd">Esc ×2</span>
                </HStack>
                <Divider />
                <HStack gap={2} align="center">
                  <StatusDot variant={state.connected ? 'success' : 'warning'} label="Desktop host" />
                  <Text type="supporting" color="secondary">
                    Desktop host: {state.connected ? 'connected' : 'not connected'}
                  </Text>
                </HStack>
                <HStack gap={2} align="center">
                  <StatusDot variant={state.micAvailable ? 'success' : 'warning'} label="Microphone" />
                  <Text type="supporting" color="secondary">
                    Microphone: {state.micAvailable ? 'ready' : 'run check inside desktop app'}
                  </Text>
                </HStack>
                <HStack gap={3}>
                  <Button
                    label="Copy diagnostics"
                    variant="secondary"
                    icon={<Copy size={15} strokeWidth={1.5} />}
                    onClick={() => {
                      sendToHost('copyDiagnostics');
                      flash(hasNativeBridge() ? 'Diagnostics copied' : 'Run Saathi.cmd for full diagnostics');
                    }}
                  />
                  <Button
                    label="Run onboarding"
                    variant="ghost"
                    onClick={() => sendToHost('openOnboarding')}
                  />
                </HStack>
              </VStack>
            </Card>
          </VStack>
        )}
      </VStack>
    </LayoutContent>
  );

  return (
    <div style={{minHeight: '100dvh'}}>
      <Layout height="fill" start={sidebar} content={main} />
    </div>
  );
}

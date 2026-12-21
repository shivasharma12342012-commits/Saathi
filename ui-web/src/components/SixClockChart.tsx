import {Card} from '@astryxdesign/core/Card';
import {HStack, VStack} from '@astryxdesign/core/Layout';
import {Heading} from '@astryxdesign/core/Heading';
import {Text} from '@astryxdesign/core/Text';
import type {StepTiming} from '../types';

const CLOCKS = [
  {key: 'see', label: 'See', color: 'var(--color-data-categorical-blue)'},
  {key: 'send', label: 'Send', color: 'var(--color-data-categorical-cyan)'},
  {key: 'think', label: 'Think', color: 'var(--color-accent)'},
  {key: 'act', label: 'Act', color: 'var(--color-data-categorical-green)'},
  {key: 'app', label: 'App', color: 'var(--color-data-categorical-teal)'},
  {key: 'check', label: 'Check', color: 'var(--color-text-secondary)'},
] as const;

interface Props {
  steps: StepTiming[];
}

export function SixClockChart({steps}: Props) {
  const totals = CLOCKS.map((c) => ({
    ...c,
    ms: steps.length ? Math.round(steps.reduce((sum, s) => sum + (s[c.key] || 0), 0) / steps.length) : 0,
  }));
  const sumMs = totals.reduce((a, b) => a + b.ms, 0);

  return (
    <Card padding={5}>
      <VStack gap={4}>
        <HStack justify="between" align="center" wrap="wrap" gap={2}>
          <VStack gap={1}>
            <Heading level={4} weight="medium">
              Six-clock latency breakdown
            </Heading>
            <Text type="supporting" color="secondary">
              Average milliseconds per action across observation, transport, inference, dispatch, app response, and check
            </Text>
          </VStack>
          <Text type="large" weight="semibold" hasTabularNumbers>
            {sumMs > 0 ? `${sumMs} ms avg` : 'No runs recorded yet'}
          </Text>
        </HStack>

        <div className="saathi-clock-bar" role="img" aria-label="Six-clock stacked bar">
          {sumMs > 0 &&
            totals.map((t) =>
              t.ms > 0 ? (
                <div
                  key={t.key}
                  title={`${t.label}: ${t.ms} ms`}
                  style={{
                    width: `${(t.ms / sumMs) * 100}%`,
                    backgroundColor: t.color,
                    minWidth: '4px',
                  }}
                />
              ) : null,
            )}
        </div>

        <HStack gap={5} wrap="wrap">
          {totals.map((t) => (
            <HStack key={t.key} gap={2} align="center">
              <span
                style={{
                  width: 8,
                  height: 8,
                  borderRadius: 2,
                  backgroundColor: t.color,
                  display: 'inline-block',
                }}
              />
              <Text type="supporting" color="secondary">
                {t.label}
              </Text>
              <Text type="supporting" weight="medium" hasTabularNumbers>
                {t.ms} ms
              </Text>
            </HStack>
          ))}
        </HStack>
      </VStack>
    </Card>
  );
}

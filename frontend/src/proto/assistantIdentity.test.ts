import { isAssistantUsername, onlineBadge, presenceLabel } from './assistantIdentity';

declare const describe: (name: string, fn: () => void) => void;
declare const it: (name: string, fn: () => void | Promise<void>) => void;
interface Expectation {
  toBe(expected: unknown): void;
  toBeUndefined(): void;
}
declare const expect: (actual: unknown) => Expectation;

describe('assistant identity presence presentation', () => {
  it('recognizes the Robot account case-insensitively', () => {
    expect(isAssistantUsername('robot')).toBe(true);
    expect(isAssistantUsername('ROBOT')).toBe(true);
    expect(isAssistantUsername('alice')).toBe(false);
    expect(isAssistantUsername(undefined)).toBe(false);
  });

  it('uses a static assistant label and never supplies an online badge', () => {
    expect(presenceLabel('robot', true)).toBe('AI assistant');
    expect(presenceLabel('robot', false)).toBe('AI assistant');
    expect(onlineBadge('robot', true)).toBeUndefined();
  });

  it('preserves online and away presentation for ordinary users', () => {
    expect(presenceLabel('alice', true)).toBe('Online');
    expect(presenceLabel('alice', false)).toBe('Away');
    expect(onlineBadge('alice', true)).toBe(true);
    expect(onlineBadge('alice', false)).toBe(false);
  });
});

// Grapheme-aware emoji helpers. Emoji counting must treat skin tones,
// ZWJ sequences, flags and keycaps as ONE grapheme (Intl.Segmenter),
// never as UTF-16 code units.

let EMOJI_RE: RegExp;
try {
  EMOJI_RE = new RegExp(
    '(\\p{Extended_Pictographic}|\\p{Regional_Indicator}|\\p{Emoji_Modifier}|[#*0-9]\\uFE0F?\\u20E3|\\u20E3)',
    'u'
  );
} catch {
  EMOJI_RE = /[\u2600-\u27BF]|[\uD83C-\uDBFF][\uDC00-\uDFFF]|\u20E3/;
}

interface SegmenterLike {
  segment(input: string): Iterable<{ segment: string }>;
}

function getSegmenter(): SegmenterLike | null {
  const Ctor = (Intl as unknown as { Segmenter?: new (locale?: string, opts?: object) => SegmenterLike }).Segmenter;
  if (typeof Ctor !== 'function') return null;
  try {
    return new Ctor(undefined, { granularity: 'grapheme' });
  } catch {
    return null;
  }
}

let cachedSegmenter: SegmenterLike | null | undefined;

export function graphemes(text: string): string[] {
  if (!text) return [];
  if (cachedSegmenter === undefined) cachedSegmenter = getSegmenter();
  if (cachedSegmenter) {
    return Array.from(cachedSegmenter.segment(text), (s) => s.segment);
  }
  // Fallback: code points (surrogate pairs stay together, ZWJ sequences split).
  return Array.from(text);
}

export function graphemeCount(text: string): number {
  return graphemes(text).length;
}

export function isEmojiGrapheme(g: string): boolean {
  return EMOJI_RE.test(g);
}

/** 1-3 emoji graphemes and nothing else (surrounding whitespace ignored). */
export function emojiOnlyGraphemes(text: string): string[] | null {
  const trimmed = text.trim();
  if (!trimmed) return null;
  const parts = graphemes(trimmed);
  if (parts.length === 0 || parts.length > 3) return null;
  if (!parts.every(isEmojiGrapheme)) return null;
  return parts;
}

/** Split text into plain/emoji runs so emoji can be wrapped in a sized span. */
export function splitEmojiRuns(text: string): { text: string; emoji: boolean }[] {
  const runs: { text: string; emoji: boolean }[] = [];
  for (const g of graphemes(text)) {
    const emoji = isEmojiGrapheme(g);
    const last = runs[runs.length - 1];
    if (last && last.emoji === emoji) last.text += g;
    else runs.push({ text: g, emoji });
  }
  return runs;
}

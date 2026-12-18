import React from 'react';
import ReactMarkdown, { type Components, type ExtraProps } from 'react-markdown';
import remarkGfm from 'remark-gfm';

// Older replies were saved with their line breaks flattened ("... * **Label:** text * **Label:** text").
// This puts the structure back. New replies that already have line breaks pass through untouched.
export function repairFlattened(src: string): string {
  const t = String(src).replace(/\r/g, '').trim();
  if (/\n/.test(t)) return t;
  return t
    .replace(/\s+\*\s+(?=[A-Z*])/g, '\n* ')
    .replace(/([.!?:])\s+(\*\*[^*\n]{2,60}:\*\*)(?=\s|$)/g, '$1\n\n$2')
    .replace(/([.!?])\s+(Overall,)/g, '$1\n\n$2');
}

export const toPlainText = (src: string): string =>
  repairFlattened(src)
    .replace(/```[\s\S]*?```/g, ' code block ')
    .replace(/^\s*(?:[*\-•]|\d+[.)])\s+/gm, '')
    .replace(/[*`#]/g, '')
    .replace(/\n+/g, '. ')
    .replace(/\.\s*\./g, '.')
    .trim();

const heading = ({ children, className }: ExtraProps & { children?: React.ReactNode; className?: string }) => (
  <h4 className={className}>{children}</h4>
);

// A line that is only a bold label, like "**The Good:**", becomes a small heading.
const components: Components = {
  h1: heading,
  h2: heading,
  h3: heading,
  h4: heading,
  a: ({ children, ...props }) => (
    <a {...props} target="_blank" rel="noopener noreferrer">
      {children}
    </a>
  ),
  p: ({ children }) => {
    const kids = React.Children.toArray(children);
    if (kids.length === 1 && React.isValidElement(kids[0]) && kids[0].type === 'strong') {
      const label = React.Children.toArray(
        (kids[0] as React.ReactElement<{ children?: React.ReactNode }>).props.children
      )
        .join('')
        .replace(/:$/, '');
      return <h4>{label}</h4>;
    }
    return <p>{children}</p>;
  },
};

// Markdown content only (no wrapper div), to sit inside an existing .md bubble.
export function MarkdownBody({ text }: { text: string }) {
  return (
    <ReactMarkdown remarkPlugins={[remarkGfm]} components={components}>
      {repairFlattened(text)}
    </ReactMarkdown>
  );
}

// Markdown content only (no bubble chrome), so it can sit inside the existing message bubble.
export function MarkdownText({ text }: { text: string }) {
  return (
    <div className="md">
      <MarkdownBody text={text} />
    </div>
  );
}

// Standalone AI reply bubble (preview shape).
export default function AiMessage({ text }: { text: string }) {
  return (
    <div className="bubble md">
      <ReactMarkdown remarkPlugins={[remarkGfm]} components={components}>
        {repairFlattened(text)}
      </ReactMarkdown>
    </div>
  );
}
import React from 'react';
import type { LinkReason } from '../../types';
import { Notice } from '../ui/Notice';

const COPY: Record<LinkReason, { title: string; body: string }> = {
  expired: {
    title: 'This link has expired',
    body: 'For security, links can only be used for a limited time. Request a new one and use the most recent email.',
  },
  used: {
    title: 'This link has already been used',
    body: 'Each link can be used once. If you still need to continue, request a new link.',
  },
  superseded: {
    title: 'A newer link was sent',
    body: 'This link was replaced by a newer email. Open the most recent message and use that link instead.',
  },
  invalid: {
    title: 'This link is invalid',
    body: 'The link may be incomplete or damaged. Request a new one and open it exactly as delivered.',
  },
};

interface LinkProblemProps {
  reason: LinkReason | string | null | undefined;
  kind?: 'sign-up' | 'reset' | 'link';
  children?: React.ReactNode;
}

export function LinkProblem({ reason, kind = 'link', children }: LinkProblemProps) {
  const normalized: LinkReason =
    reason === 'expired' || reason === 'used' || reason === 'superseded' ? reason : 'invalid';
  const copy = COPY[normalized];
  const noun = kind === 'sign-up' ? 'sign-up link' : kind === 'reset' ? 'reset link' : 'link';
  const title = copy.title.replace('This link', `This ${noun}`);
  return (
    <Notice variant="error" title={title}>
      <p>{copy.body}</p>
      {children ? <div className="cr-notice-actions">{children}</div> : null}
    </Notice>
  );
}

export default LinkProblem;

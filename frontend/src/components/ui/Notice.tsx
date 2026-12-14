import React from 'react';

export type NoticeVariant = 'info' | 'error' | 'success';

interface NoticeProps {
  variant?: NoticeVariant;
  title?: string;
  children: React.ReactNode;
  className?: string;
}

export function Notice({ variant = 'info', title, children, className }: NoticeProps) {
  return (
    <div
      className={`cr-notice cr-notice--${variant} ${className ?? ''}`.trim()}
      role={variant === 'error' ? 'alert' : 'status'}
    >
      {title ? <strong>{title}</strong> : null}
      <div>{children}</div>
    </div>
  );
}

export default Notice;

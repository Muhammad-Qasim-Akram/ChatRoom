import React from 'react';

interface LogoMarkProps {
  size?: number;
  className?: string;
  title?: string;
}

export function LogoMark({ size = 40, className, title }: LogoMarkProps) {
  return (
    <svg
      className={className}
      width={size}
      height={size}
      viewBox="0 0 64 64"
      role={title ? 'img' : undefined}
      aria-label={title}
      aria-hidden={title ? undefined : true}
      focusable="false"
    >
      {title ? <title>{title}</title> : null}
      <path
        fill="#F28C4B"
        d="M32 4c17.7 0 28 12.1 28 26.5 0 15.2-11.3 25.5-27.2 25.5-3 0-5.9-.4-8.4-1.1L12 60.4c-.9.4-1.9-.6-1.5-1.6l2.6-7C7.3 47.4 4 39.7 4 30.5 4 16.1 14.3 4 32 4Z"
      />
      <text
        x="32"
        y="43"
        fill="#fff"
        fontFamily="Arial, Helvetica, sans-serif"
        fontSize="34"
        fontWeight="700"
        textAnchor="middle"
      >
        C
      </text>
    </svg>
  );
}

interface LogoProps {
  size?: number;
  className?: string;
  wordmarkClassName?: string;
}

export function Logo({ size = 40, className, wordmarkClassName }: LogoProps) {
  return (
    <span className={`cr-logo ${className ?? ''}`.trim()}>
      <LogoMark size={size} />
      <span className={`cr-logo-wordmark ${wordmarkClassName ?? ''}`.trim()}>
        Chat<span>Room</span>
      </span>
    </span>
  );
}

export default Logo;

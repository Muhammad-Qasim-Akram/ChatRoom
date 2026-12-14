import React, { useId, useState } from 'react';
import { Eye, EyeOff } from 'lucide-react';

interface FieldProps extends React.InputHTMLAttributes<HTMLInputElement> {
  label: string;
  error?: string | null;
  hint?: string | null;
  icon?: React.ReactNode;
  trailing?: React.ReactNode;
  passwordToggle?: boolean;
  fieldClassName?: string;
}

export function Field({
  label,
  id,
  error,
  hint,
  icon,
  trailing,
  passwordToggle = false,
  fieldClassName,
  className,
  type = 'text',
  ...props
}: FieldProps) {
  const generatedId = useId().replace(/:/g, '');
  const inputId = id ?? generatedId;
  const [visible, setVisible] = useState(false);
  const effectiveType = passwordToggle && type === 'password' && visible ? 'text' : type;
  const describedBy = [error ? `${inputId}-error` : null, hint ? `${inputId}-hint` : null].filter(Boolean).join(' ') || undefined;
  const toggle = passwordToggle && type === 'password' ? (
    <button
      type="button"
      className="cr-field-toggle"
      onClick={() => setVisible((value) => !value)}
      aria-label={visible ? 'Hide password' : 'Show password'}
      aria-pressed={visible}
      tabIndex={-1}
    >
      {visible ? <EyeOff size={17} aria-hidden="true" /> : <Eye size={17} aria-hidden="true" />}
    </button>
  ) : null;

  return (
    <div className={`cr-field ${fieldClassName ?? ''}`.trim()}>
      <label className="cr-field-label" htmlFor={inputId}>
        {label}
      </label>
      <div className="cr-input-wrap">
        {icon ? <span className="cr-input-icon" aria-hidden="true">{icon}</span> : null}
        <input
          id={inputId}
          type={effectiveType}
          className={`cr-input ${icon ? 'cr-input--with-icon' : ''} ${trailing || toggle ? 'cr-input--with-trailing' : ''} ${className ?? ''}`.trim()}
          aria-invalid={error ? true : undefined}
          aria-describedby={describedBy}
          {...props}
        />
        {trailing ?? toggle}
      </div>
      {hint ? (
        <p id={`${inputId}-hint`} className="cr-field-hint">
          {hint}
        </p>
      ) : null}
      {error ? (
        <p id={`${inputId}-error`} className="cr-field-error" role="alert">
          {error}
        </p>
      ) : null}
    </div>
  );
}

export default Field;

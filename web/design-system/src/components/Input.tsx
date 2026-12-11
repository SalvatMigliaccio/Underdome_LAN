import type { InputHTMLAttributes, Ref, SelectHTMLAttributes, TextareaHTMLAttributes } from 'react';
import { useFormFieldContext } from './FormField';
import { cx } from './cx';

export interface TextInputProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'style'> {
  invalid?: boolean;
  ref?: Ref<HTMLInputElement>;
}

export function TextInput({
  id,
  invalid,
  className,
  'aria-describedby': ariaDescribedBy,
  'aria-invalid': ariaInvalid,
  ref,
  ...rest
}: TextInputProps) {
  const field = useFormFieldContext();
  const isInvalid = invalid ?? ariaInvalid ?? field?.['aria-invalid'];

  return (
    <input
      ref={ref}
      id={id ?? field?.id}
      aria-describedby={ariaDescribedBy ?? field?.['aria-describedby']}
      aria-invalid={isInvalid}
      className={cx('ud-input', Boolean(isInvalid) && 'ud-input--invalid', className)}
      {...rest}
    />
  );
}

export interface SelectProps extends Omit<SelectHTMLAttributes<HTMLSelectElement>, 'style'> {
  invalid?: boolean;
  ref?: Ref<HTMLSelectElement>;
}

export function Select({
  id,
  invalid,
  className,
  'aria-describedby': ariaDescribedBy,
  'aria-invalid': ariaInvalid,
  ref,
  children,
  ...rest
}: SelectProps) {
  const field = useFormFieldContext();
  const isInvalid = invalid ?? ariaInvalid ?? field?.['aria-invalid'];

  return (
    <select
      ref={ref}
      id={id ?? field?.id}
      aria-describedby={ariaDescribedBy ?? field?.['aria-describedby']}
      aria-invalid={isInvalid}
      className={cx('ud-select', Boolean(isInvalid) && 'ud-select--invalid', className)}
      {...rest}
    >
      {children}
    </select>
  );
}

export interface TextAreaProps extends Omit<TextareaHTMLAttributes<HTMLTextAreaElement>, 'style'> {
  invalid?: boolean;
  ref?: Ref<HTMLTextAreaElement>;
}

export function TextArea({
  id,
  invalid,
  className,
  'aria-describedby': ariaDescribedBy,
  'aria-invalid': ariaInvalid,
  ref,
  ...rest
}: TextAreaProps) {
  const field = useFormFieldContext();
  const isInvalid = invalid ?? ariaInvalid ?? field?.['aria-invalid'];

  return (
    <textarea
      ref={ref}
      id={id ?? field?.id}
      aria-describedby={ariaDescribedBy ?? field?.['aria-describedby']}
      aria-invalid={isInvalid}
      className={cx('ud-textarea', Boolean(isInvalid) && 'ud-textarea--invalid', className)}
      {...rest}
    />
  );
}

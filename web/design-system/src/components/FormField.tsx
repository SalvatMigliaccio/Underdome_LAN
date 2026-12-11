import { createContext, useContext, useId, type ReactNode } from 'react';
import { cx } from './cx';

export interface FormFieldControlProps {
  id: string;
  'aria-describedby'?: string;
  'aria-invalid'?: boolean;
}

const FormFieldContext = createContext<FormFieldControlProps | null>(null);

export function useFormFieldContext(): FormFieldControlProps | null {
  return useContext(FormFieldContext);
}

export interface FormFieldProps {
  label: string;
  htmlFor?: string;
  helpText?: string;
  error?: string;
  required?: boolean;
  className?: string;
  children: ReactNode | ((controlProps: FormFieldControlProps) => ReactNode);
}

export function FormField({
  label,
  htmlFor,
  helpText,
  error,
  required = false,
  className,
  children,
}: FormFieldProps) {
  const autoId = useId();
  const controlId = htmlFor ?? autoId;
  const helpId = helpText !== undefined && helpText.length > 0 ? `${controlId}-help` : undefined;
  const errorId = error !== undefined && error.length > 0 ? `${controlId}-error` : undefined;
  const describedBy = [helpId, errorId].filter((id): id is string => id !== undefined).join(' ');

  const controlProps: FormFieldControlProps = {
    id: controlId,
    'aria-describedby': describedBy.length > 0 ? describedBy : undefined,
    'aria-invalid': errorId !== undefined ? true : undefined,
  };

  return (
    <FormFieldContext.Provider value={controlProps}>
      <div className={cx('ud-field', className)}>
        <label className="ud-field__label" htmlFor={controlId}>
          {label}
          {required ? (
            <span className="ud-field__required" aria-hidden="true">
              *
            </span>
          ) : null}
        </label>
        {typeof children === 'function' ? children(controlProps) : children}
        {helpId !== undefined ? (
          <p id={helpId} className="ud-field__help">
            {helpText}
          </p>
        ) : null}
        {errorId !== undefined ? (
          <p id={errorId} className="ud-field__error" role="alert">
            {error}
          </p>
        ) : null}
      </div>
    </FormFieldContext.Provider>
  );
}

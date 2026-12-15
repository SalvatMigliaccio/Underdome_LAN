// Modulo "Da indirizzo web": il server scarica l'immagine (POST /api/media/from-url), il browser mostra solo
// l'anteprima da /api/media/{sha256} (piano 049; D-35, PN-10, FE-11).

import { Button, TextInput } from '@underdome/design-system';
import { useEffect, useId, useRef, useState } from 'react';
import type { KeyboardEvent } from 'react';
import type { MediaUploadResponse } from '../../api/types';
import { it } from '../../i18n/it';
import { fetchMediaFromUrl, remoteFetchErrorMessage, validateRemoteUrl } from './catalogApi';

export interface MediaUrlFormProps {
  label: string;
  disabled?: boolean;
  onFetched: (media: MediaUploadResponse) => void;
  onCancel: () => void;
  onBusyChange?: (busy: boolean) => void;
  fetchFn?: (url: string) => Promise<MediaUploadResponse>;
}

export function MediaUrlForm({
  label,
  disabled = false,
  onFetched,
  onCancel,
  onBusyChange,
  fetchFn = fetchMediaFromUrl,
}: MediaUrlFormProps) {
  const errorId = useId();
  const inputRef = useRef<HTMLInputElement>(null);
  const [value, setValue] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    inputRef.current?.focus();
  }, []);

  const locked = disabled || busy;

  const submit = async () => {
    if (locked) {
      return;
    }
    setError(null);
    const validationError = validateRemoteUrl(value, it.catalog.media);
    if (validationError !== null) {
      setError(validationError);
      return;
    }

    setBusy(true);
    onBusyChange?.(true);
    let fetched: MediaUploadResponse | null = null;
    try {
      fetched = await fetchFn(value.trim());
    } catch (err: unknown) {
      setError(remoteFetchErrorMessage(err));
    } finally {
      setBusy(false);
      onBusyChange?.(false);
    }
    if (fetched !== null) {
      setValue('');
      onFetched(fetched);
    }
  };

  // Il modulo vive dentro il <form> della finestra: niente <form> annidato, Invio intercettato qui
  // per non inviare "Salva nel catalogo".
  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      event.stopPropagation();
      void submit();
      return;
    }
    if (event.key === 'Escape' && !busy) {
      event.preventDefault();
      event.stopPropagation();
      onCancel();
    }
  };

  return (
    <div className="catalog-dropzone__url-form">
      <div className="catalog-dropzone__url-row">
        <TextInput
          ref={inputRef}
          type="url"
          inputMode="url"
          autoComplete="off"
          spellCheck={false}
          className="catalog-dropzone__url-input"
          placeholder={it.catalog.media.urlPlaceholder}
          aria-label={it.catalog.media.urlAria(label)}
          aria-describedby={error !== null ? errorId : undefined}
          invalid={error !== null}
          value={value}
          disabled={locked}
          onChange={(event) => {
            setValue(event.target.value);
          }}
          onKeyDown={handleKeyDown}
        />
        <div className="catalog-dropzone__url-actions">
          <Button
            type="button"
            variant="primary"
            disabled={locked}
            onClick={() => {
              void submit();
            }}
          >
            {it.catalog.media.urlSubmit}
          </Button>
          <Button type="button" variant="secondary" disabled={locked} onClick={onCancel}>
            {it.catalog.media.urlCancel}
          </Button>
        </div>
      </div>

      <p className="catalog-dropzone__url-status" aria-live="polite">
        {busy ? it.catalog.media.urlDownloading : ''}
      </p>

      {error !== null ? (
        <p id={errorId} className="catalog-dropzone__error" role="alert">
          {error}
        </p>
      ) : null}
    </div>
  );
}

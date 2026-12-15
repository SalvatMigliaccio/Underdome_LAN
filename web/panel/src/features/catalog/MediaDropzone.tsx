// Dropzone drag-and-drop + file picker con validazione client-side e upload immediato POST /api/media (piano 026; PN-10, FE-11).
// Piano 049 (D-35): "Da indirizzo web" e trascinamento di un link; il server scarica, l'anteprima resta /api/media/{sha256}.

import { Button, IconTrash, IconUpload } from '@underdome/design-system';
import { useEffect, useId, useRef, useState } from 'react';
import type { ChangeEvent, DragEvent } from 'react';
import type { MediaUploadResponse } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import {
  fetchMediaFromUrl,
  readDroppedUrl,
  remoteFetchErrorMessage,
  uploadMedia,
  validateMediaFile,
  validateRemoteUrl,
} from './catalogApi';
import { MediaUrlForm } from './MediaUrlForm';

export interface MediaDropzoneProps {
  label: string;
  mediaSha256: string | null;
  previewAlt: string;
  disabled?: boolean;
  onUploaded: (media: MediaUploadResponse) => void;
  onRemove: () => void;
  onUploadingChange?: (uploading: boolean) => void;
  uploadFn?: (file: File) => Promise<MediaUploadResponse>;
  fetchFn?: (url: string) => Promise<MediaUploadResponse>;
}

export function MediaDropzone({
  label,
  mediaSha256,
  previewAlt,
  disabled = false,
  onUploaded,
  onRemove,
  onUploadingChange,
  uploadFn = uploadMedia,
  fetchFn = fetchMediaFromUrl,
}: MediaDropzoneProps) {
  const inputId = useId();
  const inputRef = useRef<HTMLInputElement>(null);
  const fromUrlRef = useRef<HTMLButtonElement>(null);
  const [isDragOver, setIsDragOver] = useState(false);
  // busy: caricamento di un file o scaricamento di un link trascinato; formBusy: scaricamento dal modulo.
  const [busy, setBusy] = useState(false);
  const [remoteBusy, setRemoteBusy] = useState(false);
  const [formBusy, setFormBusy] = useState(false);
  const [urlFormOpen, setUrlFormOpen] = useState(false);
  // Dopo "Annulla" o un successo il focus torna a "Da indirizzo web" (piano 049 §5.4).
  const restoreFocusRef = useRef(false);
  const [error, setError] = useState<string | null>(null);
  const uploading = busy || formBusy;

  useEffect(() => {
    if (restoreFocusRef.current && !urlFormOpen) {
      restoreFocusRef.current = false;
      fromUrlRef.current?.focus();
    }
  }, [urlFormOpen]);

  const startBusy = () => {
    setBusy(true);
    onUploadingChange?.(true);
  };

  const endBusy = () => {
    setBusy(false);
    onUploadingChange?.(false);
  };

  const handleFile = async (file: File) => {
    setError(null);
    const validationError = validateMediaFile(file, it.catalog.media);
    if (validationError !== null) {
      setError(validationError);
      return;
    }

    startBusy();
    try {
      const uploaded = await uploadFn(file);
      onUploaded(uploaded);
    } catch (err: unknown) {
      if (err instanceof ApiError) {
        if (err.status === 413) {
          setError(err.message.length > 0 ? err.message : it.catalog.media.tooLarge);
        } else {
          setError(err.message.length > 0 ? err.message : it.catalog.media.uploadFailed);
        }
      } else {
        setError(it.catalog.media.uploadFailed);
      }
    } finally {
      endBusy();
    }
  };

  // Link trascinato da un'altra scheda: lo scarica il server, mai il browser (FE-11).
  const handleDroppedUrl = async (raw: string) => {
    setError(null);
    const validationError = validateRemoteUrl(raw, it.catalog.media);
    if (validationError !== null) {
      setError(validationError);
      return;
    }

    startBusy();
    setRemoteBusy(true);
    try {
      const fetched = await fetchFn(raw.trim());
      onUploaded(fetched);
    } catch (err: unknown) {
      setError(remoteFetchErrorMessage(err));
    } finally {
      setRemoteBusy(false);
      endBusy();
    }
  };

  const handleInputChange = (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    // Azzera il valore per consentire la riselezione dello stesso file.
    event.target.value = '';
    if (file !== undefined) {
      void handleFile(file);
    }
  };

  const handleDragOver = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    if (!disabled && !uploading) {
      setIsDragOver(true);
    }
  };

  const handleDragLeave = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setIsDragOver(false);
  };

  const handleDrop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setIsDragOver(false);
    if (disabled || uploading) {
      return;
    }
    const file = event.dataTransfer.files[0];
    if (file !== undefined) {
      void handleFile(file);
      return;
    }
    const droppedUrl = readDroppedUrl(event.dataTransfer);
    if (droppedUrl.length > 0) {
      void handleDroppedUrl(droppedUrl);
    }
  };

  const triggerFilePicker = () => {
    if (!disabled && !uploading) {
      inputRef.current?.click();
    }
  };

  const handleRemove = () => {
    setError(null);
    onRemove();
  };

  const openUrlForm = () => {
    if (!disabled && !uploading) {
      setError(null);
      setUrlFormOpen(true);
    }
  };

  const closeUrlForm = () => {
    setUrlFormOpen(false);
    restoreFocusRef.current = true;
  };

  const handleFormBusyChange = (value: boolean) => {
    setFormBusy(value);
    onUploadingChange?.(value);
  };

  const handleFetched = (media: MediaUploadResponse) => {
    onUploaded(media);
    closeUrlForm();
  };

  const fromUrlButton =
    !urlFormOpen && !disabled ? (
      <Button
        ref={fromUrlRef}
        type="button"
        variant="secondary"
        size={mediaSha256 !== null ? 'sm' : 'md'}
        className="catalog-dropzone__from-url"
        disabled={uploading}
        onClick={openUrlForm}
      >
        {it.catalog.media.fromUrl}
      </Button>
    ) : null;

  // Durante lo scaricamento di un link il testo di stato e' sotto il riquadro, non nel pulsante.
  const fileUploading = busy && !remoteBusy;

  return (
    <div className="catalog-dropzone-field">
      <input
        ref={inputRef}
        id={inputId}
        type="file"
        accept="image/png,image/jpeg,image/webp"
        aria-label={it.catalog.media.chooseFileAria(label)}
        className="catalog-dropzone__input"
        disabled={disabled || uploading}
        onChange={handleInputChange}
      />

      <div
        className={`catalog-dropzone${isDragOver ? ' catalog-dropzone--dragover' : ''}${
          mediaSha256 !== null ? ' catalog-dropzone--has-preview' : ''
        }`}
        onDragOver={handleDragOver}
        onDragLeave={handleDragLeave}
        onDrop={handleDrop}
      >
        {mediaSha256 !== null ? (
          <div className="catalog-dropzone__preview">
            <img
              src={`/api/media/${mediaSha256}`}
              alt={previewAlt}
              className="catalog-dropzone__preview-img"
            />
            <div className="catalog-dropzone__preview-actions">
              <Button
                type="button"
                variant="secondary"
                size="sm"
                disabled={disabled || uploading}
                onClick={triggerFilePicker}
              >
                {fileUploading ? it.catalog.media.uploading : it.catalog.media.replace}
              </Button>
              {fromUrlButton}
              <Button
                type="button"
                variant="danger"
                size="sm"
                disabled={disabled || uploading}
                onClick={handleRemove}
              >
                <IconTrash size={16} />
                <span>{it.catalog.media.remove}</span>
              </Button>
            </div>
          </div>
        ) : (
          <button
            type="button"
            className="catalog-dropzone__trigger"
            disabled={disabled || uploading}
            onClick={triggerFilePicker}
          >
            <IconUpload size={22} />
            <span className="catalog-dropzone__label">
              {fileUploading ? it.catalog.media.uploading : label}
            </span>
          </button>
        )}
      </div>

      <p className="catalog-dropzone__url-status" aria-live="polite">
        {remoteBusy ? it.catalog.media.urlDownloading : ''}
      </p>

      {mediaSha256 === null && fromUrlButton !== null ? (
        <div className="catalog-dropzone__url-trigger">{fromUrlButton}</div>
      ) : null}

      {urlFormOpen && !disabled ? (
        <MediaUrlForm
          label={label}
          disabled={busy}
          fetchFn={fetchFn}
          onFetched={handleFetched}
          onCancel={closeUrlForm}
          onBusyChange={handleFormBusyChange}
        />
      ) : null}

      {!disabled ? <p className="catalog-dropzone__hint">{it.catalog.media.dropHint}</p> : null}

      {error !== null ? (
        <p className="catalog-dropzone__error" role="alert">
          {error}
        </p>
      ) : null}
    </div>
  );
}

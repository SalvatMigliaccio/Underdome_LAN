// Dropzone drag-and-drop + file picker con validazione client-side e upload immediato POST /api/media (piano 026; PN-10, FE-11).

import { Button, IconTrash, IconUpload } from '@underdome/design-system';
import { useId, useRef, useState } from 'react';
import type { ChangeEvent, DragEvent } from 'react';
import type { MediaUploadResponse } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { uploadMedia, validateMediaFile } from './catalogApi';

export interface MediaDropzoneProps {
  label: string;
  mediaSha256: string | null;
  previewAlt: string;
  disabled?: boolean;
  onUploaded: (media: MediaUploadResponse) => void;
  onRemove: () => void;
  onUploadingChange?: (uploading: boolean) => void;
  uploadFn?: (file: File) => Promise<MediaUploadResponse>;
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
}: MediaDropzoneProps) {
  const inputId = useId();
  const inputRef = useRef<HTMLInputElement>(null);
  const [isDragOver, setIsDragOver] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleFile = async (file: File) => {
    setError(null);
    const validationError = validateMediaFile(file, it.catalog.media);
    if (validationError !== null) {
      setError(validationError);
      return;
    }

    setUploading(true);
    onUploadingChange?.(true);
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
      setUploading(false);
      onUploadingChange?.(false);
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
                {uploading ? it.catalog.media.uploading : it.catalog.media.replace}
              </Button>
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
              {uploading ? it.catalog.media.uploading : label}
            </span>
          </button>
        )}
      </div>

      {error !== null ? (
        <p className="catalog-dropzone__error" role="alert">
          {error}
        </p>
      ) : null}
    </div>
  );
}

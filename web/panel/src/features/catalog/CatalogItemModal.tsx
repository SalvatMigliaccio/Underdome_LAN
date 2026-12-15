// Modale "Aggiungi / Modifica gioco" fedele a GestoreCatalogo.dc.html (piano 026; PN-10, FE-11, TR-03, NF-09, NF-10).

import { Button, FormField, Modal, Select, TextInput } from '@underdome/design-system';
import { useId, useMemo, useState } from 'react';
import type { SyntheticEvent } from 'react';
import type {
  CatalogItemKindName,
  CatalogItemMutationRequest,
  CatalogLauncherName,
  MediaUploadResponse,
  PanelCatalogItemView,
  PanelStationView,
} from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import {
  createCatalogItem,
  normalizeCatalogKind,
  normalizeCatalogLauncher,
  updateCatalogItem,
} from './catalogApi';
import { MediaDropzone } from './MediaDropzone';

const KIND_OPTIONS: readonly CatalogItemKindName[] = ['Game', 'Launcher', 'App'];
const LAUNCHER_OPTIONS: readonly { value: CatalogLauncherName; label: string }[] = [
  { value: 'Steam', label: it.catalog.launcherLabels.Steam },
  { value: 'Epic', label: it.catalog.launcherLabels.Epic },
  { value: 'Riot', label: it.catalog.launcherLabels.Riot },
  { value: 'BattleNet', label: it.catalog.launcherLabels.BattleNet },
  { value: 'None', label: it.catalog.launcherSelectNone },
];

const MAX_MATCHERS = 10;

function parseMatchers(raw: string): string[] {
  const seen = new Set<string>();
  const result: string[] = [];
  for (const part of raw.split(/[\r\n,]+/)) {
    const trimmed = part.trim();
    if (trimmed.length === 0) {
      continue;
    }
    const key = trimmed.toLowerCase();
    if (!seen.has(key)) {
      seen.add(key);
      result.push(trimmed);
    }
  }
  return result;
}

function padStation(num: number): string {
  return String(num).padStart(2, '0');
}

export interface CatalogItemModalProps {
  open: boolean;
  item: PanelCatalogItemView | null;
  stations: readonly PanelStationView[];
  onClose: () => void;
  onSaved: (saved: PanelCatalogItemView, isEdit: boolean) => void;
  uploadFn?: (file: File) => Promise<MediaUploadResponse>;
  /** Scaricamento dal server da indirizzo web (piano 049; D-35). */
  fetchMediaFn?: (url: string) => Promise<MediaUploadResponse>;
}

interface FieldErrors {
  name?: string;
  launchCommand?: string;
  matchers?: string;
}

export function CatalogItemModal({
  open,
  item,
  stations,
  onClose,
  onSaved,
  uploadFn,
  fetchMediaFn,
}: CatalogItemModalProps) {
  const formId = useId();
  const isEdit = item !== null;

  const sortedStations = useMemo(
    () => [...stations].sort((a, b) => a.number - b.number),
    [stations],
  );

  const [name, setName] = useState<string>(() => item?.name ?? '');
  const [kind, setKind] = useState<CatalogItemKindName>(() =>
    item !== null ? normalizeCatalogKind(item.kind) : 'Game',
  );
  const [launcher, setLauncher] = useState<CatalogLauncherName>(() =>
    item !== null ? normalizeCatalogLauncher(item.launcher) : 'Steam',
  );
  const [launchCommand, setLaunchCommand] = useState<string>(() => item?.launchCommand ?? '');
  const [launchArguments, setLaunchArguments] = useState<string>(() => item?.launchArguments ?? '');
  const [matchersText, setMatchersText] = useState<string>(() =>
    item !== null ? item.executableMatchers.join(', ') : '',
  );
  const [description, setDescription] = useState<string>(() => item?.description ?? '');
  const [coverMediaId, setCoverMediaId] = useState<string | null>(() => item?.coverMediaId ?? null);
  const [coverSha256, setCoverSha256] = useState<string | null>(() => item?.coverSha256 ?? null);
  const [logoMediaId, setLogoMediaId] = useState<string | null>(() => item?.logoMediaId ?? null);
  const [logoSha256, setLogoSha256] = useState<string | null>(() => item?.logoSha256 ?? null);
  const [selectedStationIds, setSelectedStationIds] = useState<Set<string>>(() => {
    if (item !== null) {
      return new Set(item.stationIds);
    }
    return new Set(stations.map((s) => s.id));
  });

  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({});
  const [serverError, setServerError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [coverUploading, setCoverUploading] = useState(false);
  const [logoUploading, setLogoUploading] = useState(false);

  const isUploading = coverUploading || logoUploading;

  const toggleStation = (stationId: string) => {
    setSelectedStationIds((prev) => {
      const next = new Set(prev);
      if (next.has(stationId)) {
        next.delete(stationId);
      } else {
        next.add(stationId);
      }
      return next;
    });
  };

  const selectAllStations = () => {
    setSelectedStationIds(new Set(sortedStations.map((s) => s.id)));
  };

  const clearAllStations = () => {
    setSelectedStationIds(new Set());
  };

  const handleKindChange = (nextKind: CatalogItemKindName) => {
    setKind(nextKind);
    if (nextKind !== 'Game') {
      setFieldErrors((prev) => ({ ...prev, matchers: undefined }));
    }
  };

  const handleSubmit = async (event: SyntheticEvent<HTMLFormElement>) => {
    event.preventDefault();
    setServerError(null);

    const trimmedName = name.trim();
    const trimmedCommand = launchCommand.trim();
    const matchers = parseMatchers(matchersText);
    const errors: FieldErrors = {};

    if (trimmedName.length === 0 || trimmedName.length > 100) {
      errors.name = it.catalog.modal.validation.nameRequired;
    }

    if (trimmedCommand.length === 0) {
      errors.launchCommand = it.catalog.modal.validation.launchCommandRequired;
    }

    if (kind === 'Game' && matchers.length === 0) {
      errors.matchers = it.catalog.modal.validation.matchersRequired;
    } else if (matchers.length > MAX_MATCHERS) {
      errors.matchers = it.catalog.modal.validation.maxMatchers;
    }

    if (
      errors.name !== undefined ||
      errors.launchCommand !== undefined ||
      errors.matchers !== undefined
    ) {
      setFieldErrors(errors);
      return;
    }

    setFieldErrors({});
    setSaving(true);

    const orderedSelectedIds = sortedStations
      .filter((s) => selectedStationIds.has(s.id))
      .map((s) => s.id);

    const payload: CatalogItemMutationRequest = {
      name: trimmedName,
      kind,
      launcher,
      launchCommand: trimmedCommand,
      launchArguments: launchArguments.trim().length > 0 ? launchArguments.trim() : null,
      executableMatchers: matchers,
      description: description.trim(),
      coverMediaId,
      logoMediaId,
      stationIds: orderedSelectedIds,
    };

    try {
      const saved =
        item !== null
          ? await updateCatalogItem(item.id, payload)
          : await createCatalogItem(payload);
      onSaved(saved, isEdit);
    } catch (err: unknown) {
      if (err instanceof ApiError) {
        setServerError(err.message);
      } else {
        setServerError(it.errors.generic);
      }
    } finally {
      setSaving(false);
    }
  };

  return (
    <Modal
      open={open}
      title={isEdit ? it.catalog.modal.editTitle : it.catalog.modal.addTitle}
      closeLabel={it.catalog.modal.close}
      onClose={onClose}
      size="lg"
      footer={
        <>
          <Button type="button" variant="ghost" disabled={saving} onClick={onClose}>
            {it.catalog.modal.cancel}
          </Button>
          <Button type="submit" form={formId} variant="primary" disabled={saving || isUploading}>
            {saving ? it.catalog.modal.saving : it.catalog.modal.save}
          </Button>
        </>
      }
    >
      <form
        id={formId}
        className="catalog-form"
        noValidate
        onSubmit={(e) => {
          void handleSubmit(e);
        }}
      >
        {serverError !== null ? (
          <div className="catalog-form__error" role="alert">
            {serverError}
          </div>
        ) : null}

        <div className="catalog-form__grid">
          <FormField label={it.catalog.modal.nameLabel} required error={fieldErrors.name}>
            <TextInput
              value={name}
              maxLength={100}
              placeholder={it.catalog.modal.namePlaceholder}
              disabled={saving}
              onChange={(e) => {
                setName(e.target.value);
                if (fieldErrors.name !== undefined) {
                  setFieldErrors((prev) => ({ ...prev, name: undefined }));
                }
              }}
            />
          </FormField>

          <div className="ud-field">
            <span className="ud-field__label">{it.catalog.modal.kindLabel}</span>
            <div
              className="catalog-kind-group"
              role="group"
              aria-label={it.catalog.modal.kindLabel}
            >
              {KIND_OPTIONS.map((option) => {
                const active = kind === option;
                return (
                  <button
                    key={option}
                    type="button"
                    className={`catalog-kind-btn${active ? ' catalog-kind-btn--active' : ''}`}
                    aria-pressed={active}
                    disabled={saving}
                    onClick={() => {
                      handleKindChange(option);
                    }}
                  >
                    {it.catalog.kindLabels[option]}
                  </button>
                );
              })}
            </div>
          </div>

          <FormField label={it.catalog.modal.launcherLabel}>
            <Select
              value={launcher}
              disabled={saving}
              onChange={(e) => {
                setLauncher(e.target.value as CatalogLauncherName);
              }}
            >
              {LAUNCHER_OPTIONS.map((opt) => (
                <option key={opt.value} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </Select>
          </FormField>

          <FormField
            label={it.catalog.modal.launchCommandLabel}
            required
            error={fieldErrors.launchCommand}
          >
            <TextInput
              value={launchCommand}
              maxLength={512}
              placeholder={it.catalog.modal.launchCommandPlaceholder}
              disabled={saving}
              onChange={(e) => {
                setLaunchCommand(e.target.value);
                if (fieldErrors.launchCommand !== undefined) {
                  setFieldErrors((prev) => ({ ...prev, launchCommand: undefined }));
                }
              }}
            />
          </FormField>
        </div>

        <FormField
          label={it.catalog.modal.matchersLabel}
          required={kind === 'Game'}
          helpText={it.catalog.modal.matchersHelp}
          error={fieldErrors.matchers}
        >
          <TextInput
            value={matchersText}
            placeholder={it.catalog.modal.matchersPlaceholder}
            disabled={saving}
            onChange={(e) => {
              setMatchersText(e.target.value);
              if (fieldErrors.matchers !== undefined) {
                setFieldErrors((prev) => ({ ...prev, matchers: undefined }));
              }
            }}
          />
        </FormField>

        <div className="catalog-form__grid">
          <FormField label={it.catalog.modal.descriptionLabel}>
            <TextInput
              value={description}
              maxLength={200}
              placeholder={it.catalog.modal.descriptionPlaceholder}
              disabled={saving}
              onChange={(e) => {
                setDescription(e.target.value);
              }}
            />
          </FormField>

          <FormField label={it.catalog.modal.launchArgumentsLabel}>
            <TextInput
              value={launchArguments}
              maxLength={512}
              placeholder={it.catalog.modal.launchArgumentsPlaceholder}
              disabled={saving}
              onChange={(e) => {
                setLaunchArguments(e.target.value);
              }}
            />
          </FormField>
        </div>

        <div className="catalog-form__grid">
          <MediaDropzone
            label={it.catalog.modal.coverDropzoneLabel}
            mediaSha256={coverSha256}
            previewAlt={it.catalog.modal.coverPreviewAlt}
            disabled={saving}
            uploadFn={uploadFn}
            fetchFn={fetchMediaFn}
            onUploadingChange={setCoverUploading}
            onUploaded={(media) => {
              setCoverMediaId(media.id);
              setCoverSha256(media.sha256);
            }}
            onRemove={() => {
              setCoverMediaId(null);
              setCoverSha256(null);
            }}
          />

          <MediaDropzone
            label={it.catalog.modal.logoDropzoneLabel}
            mediaSha256={logoSha256}
            previewAlt={it.catalog.modal.logoPreviewAlt}
            disabled={saving}
            uploadFn={uploadFn}
            fetchFn={fetchMediaFn}
            onUploadingChange={setLogoUploading}
            onUploaded={(media) => {
              setLogoMediaId(media.id);
              setLogoSha256(media.sha256);
            }}
            onRemove={() => {
              setLogoMediaId(null);
              setLogoSha256(null);
            }}
          />
        </div>

        <div className="catalog-stations-picker">
          <div className="catalog-stations-picker__header">
            <span className="ud-field__label">{it.catalog.modal.stationsLabel}</span>
            {sortedStations.length > 0 ? (
              <div className="catalog-stations-picker__quick">
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={saving}
                  onClick={selectAllStations}
                >
                  {it.catalog.modal.stationsSelectAll}
                </Button>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={saving}
                  onClick={clearAllStations}
                >
                  {it.catalog.modal.stationsSelectNone}
                </Button>
              </div>
            ) : null}
          </div>

          {sortedStations.length === 0 ? (
            <p className="catalog-stations-picker__empty">{it.catalog.modal.stationsEmpty}</p>
          ) : (
            <div
              className="catalog-station-chips"
              role="group"
              aria-label={it.catalog.modal.stationsLabel}
            >
              {sortedStations.map((station) => {
                const numLabel = padStation(station.number);
                const selected = selectedStationIds.has(station.id);
                return (
                  <button
                    key={station.id}
                    type="button"
                    className={`catalog-station-chip${
                      selected ? ' catalog-station-chip--selected' : ''
                    }`}
                    aria-pressed={selected}
                    aria-label={it.catalog.modal.stationChipAria(numLabel, station.displayName)}
                    disabled={saving}
                    onClick={() => {
                      toggleStation(station.id);
                    }}
                  >
                    {numLabel}
                  </button>
                );
              })}
            </div>
          )}
        </div>
      </form>
    </Modal>
  );
}

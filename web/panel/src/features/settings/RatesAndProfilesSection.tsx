// Sezione Tariffe e Profili postazione (piano 027; PN-12, PN-13, TR-01, D-23, NF-09, NF-10).

import {
  Button,
  Card,
  DataTable,
  FormField,
  SectionHeading,
  Select,
  TextArea,
  TextInput,
} from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import type { PanelStationView, StationProfileView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { formatCents } from '../../lib/format';
import { parseEuroToCents } from '../cash/parseEuroToCents';
import { assignStationProfile, getProfiles, updateProfile, updateStationRate } from './settingsApi';

const MIN_RATE_CENTS = 1;
const MAX_RATE_CENTS = 100_000;
const MAX_NAME_LENGTH = 64;
const MAX_OVERLAY_LENGTH = 64;

export interface RatesAndProfilesSectionProps {
  stations: PanelStationView[];
  isAdmin: boolean;
  onStationsChanged: () => Promise<void>;
  onFeedback: (tone: 'info' | 'error', message: string) => void;
}

interface ProfileDraft {
  name: string;
  overlayCombo: string;
  excludedInputText: string;
}

function padStation(num: number): string {
  return String(num).padStart(2, '0');
}

/** Formatta centesimi interi come stringa euro senza simbolo (es. 350 -> "3,50") senza float. */
function formatCentsInput(cents: number): string {
  const safe = Math.max(0, Math.trunc(cents));
  const euros = Math.floor(safe / 100);
  const remainder = safe % 100;
  return `${String(euros)},${String(remainder).padStart(2, '0')}`;
}

function parseExcludedDevicesText(raw: string): string[] {
  const parts = raw
    .split(/[\n,]/)
    .map((entry) => entry.trim())
    .filter((entry) => entry.length > 0);
  const unique: string[] = [];
  const seen = new Set<string>();
  for (const part of parts) {
    const key = part.toLowerCase();
    if (!seen.has(key)) {
      seen.add(key);
      unique.push(part);
    }
  }
  return unique;
}

function buildProfileDrafts(profiles: StationProfileView[]): Record<string, ProfileDraft> {
  const drafts: Record<string, ProfileDraft> = {};
  for (const profile of profiles) {
    drafts[profile.id] = {
      name: profile.name,
      overlayCombo: profile.overlayCombo,
      excludedInputText: profile.excludedInputDevices.join('\n'),
    };
  }
  return drafts;
}

export function RatesAndProfilesSection({
  stations,
  isAdmin,
  onStationsChanged,
  onFeedback,
}: RatesAndProfilesSectionProps) {
  const [profiles, setProfiles] = useState<StationProfileView[]>([]);
  const [loadingProfiles, setLoadingProfiles] = useState(true);
  const [profilesError, setProfilesError] = useState<string | null>(null);

  const [rateDrafts, setRateDrafts] = useState<Record<string, string>>({});
  const [profileSelectionDrafts, setProfileSelectionDrafts] = useState<Record<string, string>>({});
  const [profileDrafts, setProfileDrafts] = useState<Record<string, ProfileDraft>>({});

  const [savingRateId, setSavingRateId] = useState<string | null>(null);
  const [savingStationProfileId, setSavingStationProfileId] = useState<string | null>(null);
  const [savingProfileId, setSavingProfileId] = useState<string | null>(null);

  const loadProfiles = useCallback(async () => {
    setLoadingProfiles(true);
    try {
      const list = await getProfiles();
      setProfiles(list);
      setProfileDrafts(buildProfileDrafts(list));
      setProfilesError(null);
    } catch (err: unknown) {
      setProfilesError(err instanceof ApiError ? err.message : it.settings.rates.loadError);
    } finally {
      setLoadingProfiles(false);
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void getProfiles()
      .then((list) => {
        if (cancelled) {
          return;
        }
        setProfiles(list);
        setProfileDrafts(buildProfileDrafts(list));
        setProfilesError(null);
        setLoadingProfiles(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setProfilesError(err instanceof ApiError ? err.message : it.settings.rates.loadError);
        setLoadingProfiles(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const handleSaveStationRate = useCallback(
    async (station: PanelStationView) => {
      const raw = rateDrafts[station.id] ?? formatCentsInput(station.rateCentsPerHour);
      const cents = parseEuroToCents(raw);
      if (cents === null || cents < MIN_RATE_CENTS || cents > MAX_RATE_CENTS) {
        onFeedback('error', it.settings.rates.rateInvalid);
        return;
      }

      setSavingRateId(station.id);
      try {
        const updated = await updateStationRate(station.id, cents);
        setRateDrafts((prev) => ({
          ...prev,
          [station.id]: formatCentsInput(updated.centsPerHour),
        }));
        onFeedback(
          'info',
          it.settings.rates.rateSaved(
            padStation(station.number),
            formatCents(updated.centsPerHour),
          ),
        );
        await onStationsChanged();
      } catch (err: unknown) {
        onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setSavingRateId(null);
      }
    },
    [onFeedback, onStationsChanged, rateDrafts],
  );

  const handleSaveStationProfile = useCallback(
    async (station: PanelStationView) => {
      const selectedProfileId = profileSelectionDrafts[station.id] ?? station.profileId;
      setSavingStationProfileId(station.id);
      try {
        const updated = await assignStationProfile(station.id, {
          profileId: selectedProfileId,
        });
        onFeedback(
          'info',
          it.settings.rates.stationProfileSaved(padStation(station.number), updated.profileName),
        );
        await onStationsChanged();
      } catch (err: unknown) {
        onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setSavingStationProfileId(null);
      }
    },
    [onFeedback, onStationsChanged, profileSelectionDrafts],
  );

  const handleSaveProfileDetails = useCallback(
    async (profile: StationProfileView) => {
      const draft = profileDrafts[profile.id];
      if (draft === undefined) {
        return;
      }

      const trimmedName = draft.name.trim();
      if (trimmedName.length === 0 || trimmedName.length > MAX_NAME_LENGTH) {
        onFeedback('error', it.settings.rates.profileNameRequired);
        return;
      }

      const trimmedOverlay = draft.overlayCombo.trim();
      if (trimmedOverlay.length === 0 || trimmedOverlay.length > MAX_OVERLAY_LENGTH) {
        onFeedback('error', it.settings.rates.profileOverlayRequired);
        return;
      }

      const excludedInputDevices = parseExcludedDevicesText(draft.excludedInputText);
      setSavingProfileId(profile.id);
      try {
        const updated = await updateProfile(profile.id, {
          name: trimmedName,
          overlayCombo: trimmedOverlay,
          excludedInputDevices,
        });
        setProfiles((prev) => prev.map((item) => (item.id === updated.id ? updated : item)));
        setProfileDrafts((prev) => ({
          ...prev,
          [updated.id]: {
            name: updated.name,
            overlayCombo: updated.overlayCombo,
            excludedInputText: updated.excludedInputDevices.join('\n'),
          },
        }));
        onFeedback('info', it.settings.rates.profileSaved(updated.name));
        await onStationsChanged();
      } catch (err: unknown) {
        onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setSavingProfileId(null);
      }
    },
    [onFeedback, onStationsChanged, profileDrafts],
  );

  return (
    <div className="settings-section">
      <div className="settings-notice" role="note">
        {it.settings.rates.sessionNotice}
      </div>

      <Card border="standard" topBarTone="accent" padded>
        <div className="settings-card-header">
          <SectionHeading level="h2">{it.settings.rates.stationsHeading}</SectionHeading>
        </div>

        {stations.length === 0 ? (
          <p className="settings-empty">{it.settings.rates.emptyStations}</p>
        ) : (
          <DataTable caption={it.settings.rates.tableCaption} captionHidden>
            <thead>
              <tr>
                <th scope="col">{it.settings.rates.colNumber}</th>
                <th scope="col">{it.settings.rates.colName}</th>
                <th scope="col">{it.settings.rates.colRate}</th>
                <th scope="col">{it.settings.rates.colProfile}</th>
              </tr>
            </thead>
            <tbody>
              {stations.map((station) => {
                const padded = padStation(station.number);
                const rateValue =
                  rateDrafts[station.id] ?? formatCentsInput(station.rateCentsPerHour);
                const selectedProfileId = profileSelectionDrafts[station.id] ?? station.profileId;

                return (
                  <tr key={station.id}>
                    <td className="settings-mono">{padded}</td>
                    <td>{station.displayName}</td>
                    <td>
                      {isAdmin ? (
                        <div className="settings-inline-control">
                          <TextInput
                            className="settings-rate-input"
                            inputMode="decimal"
                            aria-label={it.settings.rates.rateInputAria(padded)}
                            value={rateValue}
                            onChange={(event) => {
                              const value = event.target.value;
                              setRateDrafts((prev) => ({ ...prev, [station.id]: value }));
                            }}
                          />
                          <Button
                            type="button"
                            variant="secondary"
                            size="sm"
                            loading={savingRateId === station.id}
                            disabled={savingRateId !== null}
                            onClick={() => {
                              void handleSaveStationRate(station);
                            }}
                          >
                            {it.settings.rates.saveRate}
                          </Button>
                        </div>
                      ) : (
                        <span className="settings-mono">
                          {it.stations.ratePerHour(formatCents(station.rateCentsPerHour))}
                        </span>
                      )}
                    </td>
                    <td>
                      {isAdmin ? (
                        <div className="settings-inline-control">
                          <Select
                            className="settings-profile-select"
                            aria-label={it.settings.rates.profileSelectAria(padded)}
                            value={selectedProfileId}
                            disabled={profiles.length === 0}
                            onChange={(event) => {
                              const value = event.target.value;
                              setProfileSelectionDrafts((prev) => ({
                                ...prev,
                                [station.id]: value,
                              }));
                            }}
                          >
                            {profiles.length === 0 ? (
                              <option value={station.profileId}>{station.profileName}</option>
                            ) : (
                              profiles.map((profile) => (
                                <option key={profile.id} value={profile.id}>
                                  {profile.name}
                                </option>
                              ))
                            )}
                          </Select>
                          <Button
                            type="button"
                            variant="secondary"
                            size="sm"
                            loading={savingStationProfileId === station.id}
                            disabled={savingStationProfileId !== null || profiles.length === 0}
                            onClick={() => {
                              void handleSaveStationProfile(station);
                            }}
                          >
                            {it.settings.rates.saveProfile}
                          </Button>
                        </div>
                      ) : (
                        <span>{station.profileName}</span>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </DataTable>
        )}
      </Card>

      <Card border="standard" topBarTone="accent" padded>
        <div className="settings-card-header">
          <SectionHeading level="h2">{it.settings.rates.profilesHeading}</SectionHeading>
        </div>

        {loadingProfiles ? (
          <p className="settings-state__text" role="status">
            {it.settings.rates.loading}
          </p>
        ) : profilesError !== null ? (
          <div className="settings-state" role="alert">
            <p className="settings-state__error">{profilesError}</p>
            <Button
              type="button"
              variant="secondary"
              onClick={() => {
                void loadProfiles();
              }}
            >
              {it.settings.retry}
            </Button>
          </div>
        ) : profiles.length === 0 ? (
          <p className="settings-empty">{it.settings.rates.emptyProfiles}</p>
        ) : (
          <div className="settings-profiles-grid">
            {profiles.map((profile) => {
              const draft = profileDrafts[profile.id] ?? {
                name: profile.name,
                overlayCombo: profile.overlayCombo,
                excludedInputText: profile.excludedInputDevices.join('\n'),
              };

              return (
                <div key={profile.id} className="settings-profile-card">
                  <h3 className="settings-profile-card__title">{profile.name}</h3>
                  {isAdmin ? (
                    <form
                      className="settings-form"
                      onSubmit={(event) => {
                        event.preventDefault();
                        void handleSaveProfileDetails(profile);
                      }}
                    >
                      <FormField label={it.settings.rates.profileNameLabel} required>
                        <TextInput
                          value={draft.name}
                          maxLength={MAX_NAME_LENGTH}
                          onChange={(event) => {
                            const value = event.target.value;
                            setProfileDrafts((prev) => ({
                              ...prev,
                              [profile.id]: { ...draft, name: value },
                            }));
                          }}
                        />
                      </FormField>

                      <FormField label={it.settings.rates.profileOverlayLabel} required>
                        <TextInput
                          value={draft.overlayCombo}
                          maxLength={MAX_OVERLAY_LENGTH}
                          placeholder={it.settings.rates.profileOverlayPlaceholder}
                          onChange={(event) => {
                            const value = event.target.value;
                            setProfileDrafts((prev) => ({
                              ...prev,
                              [profile.id]: { ...draft, overlayCombo: value },
                            }));
                          }}
                        />
                      </FormField>

                      <FormField label={it.settings.rates.profileExcludedLabel}>
                        <TextArea
                          rows={3}
                          value={draft.excludedInputText}
                          placeholder={it.settings.rates.profileExcludedPlaceholder}
                          onChange={(event) => {
                            const value = event.target.value;
                            setProfileDrafts((prev) => ({
                              ...prev,
                              [profile.id]: { ...draft, excludedInputText: value },
                            }));
                          }}
                        />
                      </FormField>

                      <div className="settings-form__actions">
                        <Button
                          type="submit"
                          variant="primary"
                          loading={savingProfileId === profile.id}
                          disabled={savingProfileId !== null}
                        >
                          {it.settings.rates.profileSaveButton}
                        </Button>
                      </div>
                    </form>
                  ) : (
                    <dl className="settings-readonly-list">
                      <div className="settings-readonly-list__row">
                        <dt>{it.settings.rates.profileOverlayLabel}</dt>
                        <dd className="settings-mono">{profile.overlayCombo}</dd>
                      </div>
                      <div className="settings-readonly-list__row">
                        <dt>{it.settings.rates.profileExcludedLabel}</dt>
                        <dd>
                          {profile.excludedInputDevices.length > 0
                            ? profile.excludedInputDevices.join(', ')
                            : it.settings.rates.profileExcludedEmpty}
                        </dd>
                      </div>
                    </dl>
                  )}
                </div>
              );
            })}
          </div>
        )}
      </Card>
    </div>
  );
}

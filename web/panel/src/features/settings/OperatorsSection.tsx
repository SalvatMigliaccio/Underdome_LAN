// Sezione Operatori e PIN (solo Admin; piano 027; PN-14, SC-14, NF-10).

import {
  Button,
  Card,
  DataTable,
  FormField,
  IconEdit,
  IconLock,
  IconPlus,
  Modal,
  SectionHeading,
  Select,
  StatusBadge,
  TextInput,
} from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import type { OperatorRole, OperatorView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { formatDateTimeRome } from '../../lib/format';
import { createOperator, getOperators, updateOperator } from './settingsApi';

const PIN_PATTERN = /^\d{6,8}$/;
const MAX_NAME_LENGTH = 64;

export interface OperatorsSectionProps {
  onFeedback: (tone: 'info' | 'error', message: string) => void;
}

interface OperatorModalState {
  mode: 'create' | 'edit';
  operator: OperatorView | null;
}

function isLockedOut(operator: OperatorView, nowMs: number = Date.now()): boolean {
  if (operator.lockedUntil === null) {
    return false;
  }
  const lockedMs = Date.parse(operator.lockedUntil);
  return Number.isFinite(lockedMs) && lockedMs > nowMs;
}

export function OperatorsSection({ onFeedback }: OperatorsSectionProps) {
  const [operators, setOperators] = useState<OperatorView[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [unlockingId, setUnlockingId] = useState<string | null>(null);

  const [modal, setModal] = useState<OperatorModalState | null>(null);
  const [name, setName] = useState('');
  const [role, setRole] = useState<OperatorRole>('Operator');
  const [isEnabled, setIsEnabled] = useState(true);
  const [pin, setPin] = useState('');
  const [modalError, setModalError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const loadOperators = useCallback(async () => {
    setLoading(true);
    try {
      const list = await getOperators();
      setOperators(list);
      setLoadError(null);
    } catch (err: unknown) {
      setLoadError(err instanceof ApiError ? err.message : it.settings.operators.loadError);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void getOperators()
      .then((list) => {
        if (cancelled) {
          return;
        }
        setOperators(list);
        setLoadError(null);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setLoadError(err instanceof ApiError ? err.message : it.settings.operators.loadError);
        setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const closeModal = useCallback(() => {
    setModal(null);
    setPin('');
    setModalError(null);
  }, []);

  const openCreateModal = useCallback(() => {
    setName('');
    setRole('Operator');
    setIsEnabled(true);
    setPin('');
    setModalError(null);
    setModal({ mode: 'create', operator: null });
  }, []);

  const openEditModal = useCallback((operator: OperatorView) => {
    setName(operator.name);
    setRole(operator.role);
    setIsEnabled(operator.isEnabled);
    setPin('');
    setModalError(null);
    setModal({ mode: 'edit', operator });
  }, []);

  const handleQuickUnlock = useCallback(
    async (operator: OperatorView) => {
      setUnlockingId(operator.id);
      try {
        const updated = await updateOperator(operator.id, { unlock: true });
        setOperators((prev) => prev.map((item) => (item.id === updated.id ? updated : item)));
        onFeedback('info', it.settings.operators.unlockedFeedback(updated.name));
      } catch (err: unknown) {
        onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setUnlockingId(null);
      }
    },
    [onFeedback],
  );

  const handleModalUnlock = useCallback(async () => {
    if (modal?.operator === null || modal === null) {
      return;
    }
    setSaving(true);
    setModalError(null);
    try {
      const updated = await updateOperator(modal.operator.id, { unlock: true });
      setOperators((prev) => prev.map((item) => (item.id === updated.id ? updated : item)));
      setModal({ mode: 'edit', operator: updated });
      onFeedback('info', it.settings.operators.unlockedFeedback(updated.name));
    } catch (err: unknown) {
      setModalError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSaving(false);
    }
  }, [modal, onFeedback]);

  const handleSubmit = useCallback(
    async (event: React.SyntheticEvent<HTMLFormElement>) => {
      event.preventDefault();
      if (modal === null) {
        return;
      }

      const trimmedName = name.trim();
      if (trimmedName.length === 0 || trimmedName.length > MAX_NAME_LENGTH) {
        setModalError(it.settings.operators.modal.validation.nameRequired);
        return;
      }

      const trimmedPin = pin.trim();
      if (modal.mode === 'create') {
        if (!PIN_PATTERN.test(trimmedPin)) {
          setModalError(it.settings.operators.modal.validation.pinInvalid);
          return;
        }
      } else if (trimmedPin.length > 0 && !PIN_PATTERN.test(trimmedPin)) {
        setModalError(it.settings.operators.modal.validation.pinInvalid);
        return;
      }

      setSaving(true);
      setModalError(null);
      try {
        if (modal.mode === 'create') {
          const created = await createOperator({
            name: trimmedName,
            pin: trimmedPin,
            role,
          });
          setPin('');
          setOperators((prev) =>
            [...prev, created].sort((a, b) => a.name.localeCompare(b.name, 'it')),
          );
          onFeedback('info', it.settings.operators.createdFeedback(created.name));
          closeModal();
        } else if (modal.operator !== null) {
          const updated = await updateOperator(modal.operator.id, {
            name: trimmedName,
            role,
            isEnabled,
            ...(trimmedPin.length > 0 ? { newPin: trimmedPin } : {}),
          });
          setPin('');
          setOperators((prev) =>
            prev
              .map((item) => (item.id === updated.id ? updated : item))
              .sort((a, b) => a.name.localeCompare(b.name, 'it')),
          );
          onFeedback('info', it.settings.operators.updatedFeedback(updated.name));
          closeModal();
        }
      } catch (err: unknown) {
        if (err instanceof ApiError && err.status === 409) {
          setModalError(
            err.message.trim().length > 0 ? err.message : it.settings.operators.conflictFallback,
          );
        } else {
          setModalError(err instanceof ApiError ? err.message : it.errors.generic);
        }
      } finally {
        setSaving(false);
      }
    },
    [closeModal, isEnabled, modal, name, onFeedback, pin, role],
  );

  return (
    <div className="settings-section">
      <Card border="standard" topBarTone="accent" padded>
        <div className="settings-card-header">
          <SectionHeading level="h2">{it.settings.operators.heading}</SectionHeading>
          <Button type="button" variant="primary" onClick={openCreateModal}>
            <IconPlus size={18} />
            {it.settings.operators.addButton}
          </Button>
        </div>

        {loading ? (
          <p className="settings-state__text" role="status">
            {it.settings.operators.loading}
          </p>
        ) : loadError !== null ? (
          <div className="settings-state" role="alert">
            <p className="settings-state__error">{loadError}</p>
            <Button
              type="button"
              variant="secondary"
              onClick={() => {
                void loadOperators();
              }}
            >
              {it.settings.retry}
            </Button>
          </div>
        ) : operators.length === 0 ? (
          <p className="settings-empty">{it.settings.operators.empty}</p>
        ) : (
          <DataTable caption={it.settings.operators.tableCaption} captionHidden>
            <thead>
              <tr>
                <th scope="col">{it.settings.operators.colName}</th>
                <th scope="col">{it.settings.operators.colRole}</th>
                <th scope="col">{it.settings.operators.colStatus}</th>
                <th scope="col">{it.settings.operators.colActions}</th>
              </tr>
            </thead>
            <tbody>
              {operators.map((op) => {
                const locked = isLockedOut(op);
                return (
                  <tr key={op.id}>
                    <td className="settings-cell-strong">{op.name}</td>
                    <td>
                      {op.role === 'Admin'
                        ? it.settings.operators.roleAdmin
                        : it.settings.operators.roleOperator}
                    </td>
                    <td>
                      <div className="settings-status-stack">
                        {!op.isEnabled ? (
                          <StatusBadge tone="slate" label={it.settings.operators.statusDisabled} />
                        ) : locked ? (
                          <StatusBadge tone="hazard" label={it.settings.operators.statusLocked} />
                        ) : (
                          <StatusBadge tone="phosphor" label={it.settings.operators.statusActive} />
                        )}
                        {locked && op.lockedUntil !== null ? (
                          <span className="settings-subtext">
                            {it.settings.operators.lockedUntilInfo(
                              formatDateTimeRome(op.lockedUntil),
                            )}
                          </span>
                        ) : null}
                      </div>
                    </td>
                    <td>
                      <div className="settings-row-actions">
                        <Button
                          type="button"
                          variant="secondary"
                          size="sm"
                          onClick={() => {
                            openEditModal(op);
                          }}
                        >
                          <IconEdit size={16} />
                          {it.settings.operators.editButton}
                        </Button>
                        {locked ? (
                          <Button
                            type="button"
                            variant="danger"
                            size="sm"
                            loading={unlockingId === op.id}
                            disabled={unlockingId !== null}
                            onClick={() => {
                              void handleQuickUnlock(op);
                            }}
                          >
                            <IconLock size={16} />
                            {it.settings.operators.unlockButton}
                          </Button>
                        ) : null}
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </DataTable>
        )}
      </Card>

      <Modal
        open={modal !== null}
        title={
          modal?.mode === 'edit' && modal.operator !== null
            ? it.settings.operators.modal.editTitle(modal.operator.name)
            : it.settings.operators.modal.addTitle
        }
        closeLabel={it.settings.operators.modal.close}
        onClose={closeModal}
        size="md"
        footer={
          <div className="settings-modal-footer">
            <Button type="button" variant="secondary" onClick={closeModal} disabled={saving}>
              {it.settings.cancel}
            </Button>
            <Button
              type="submit"
              form="settings-operator-form"
              variant="primary"
              loading={saving}
              disabled={saving}
            >
              {modal?.mode === 'edit'
                ? it.settings.operators.modal.saveEdit
                : it.settings.operators.modal.saveCreate}
            </Button>
          </div>
        }
      >
        <form
          id="settings-operator-form"
          className="settings-form"
          noValidate
          onSubmit={(event) => {
            void handleSubmit(event);
          }}
        >
          {modalError !== null ? (
            <div className="settings-form-error" role="alert">
              {modalError}
            </div>
          ) : null}

          <FormField label={it.settings.operators.modal.nameLabel} required>
            <TextInput
              value={name}
              maxLength={MAX_NAME_LENGTH}
              placeholder={it.settings.operators.modal.namePlaceholder}
              onChange={(event) => {
                setName(event.target.value);
              }}
            />
          </FormField>

          <FormField label={it.settings.operators.modal.roleLabel} required>
            <Select
              value={role}
              onChange={(event) => {
                setRole(event.target.value as OperatorRole);
              }}
            >
              <option value="Operator">{it.settings.operators.roleOperator}</option>
              <option value="Admin">{it.settings.operators.roleAdmin}</option>
            </Select>
          </FormField>

          {modal?.mode === 'edit' ? (
            <label className="settings-checkbox-row">
              <input
                type="checkbox"
                className="settings-checkbox"
                checked={isEnabled}
                onChange={(event) => {
                  setIsEnabled(event.target.checked);
                }}
              />
              <span className="settings-checkbox-row__label">
                {it.settings.operators.modal.enabledLabel}
              </span>
            </label>
          ) : null}

          <FormField
            label={
              modal?.mode === 'edit'
                ? it.settings.operators.modal.pinLabelEdit
                : it.settings.operators.modal.pinLabelCreate
            }
            helpText={it.settings.operators.modal.pinHelp}
            required={modal?.mode === 'create'}
          >
            <TextInput
              type="password"
              inputMode="numeric"
              autoComplete="new-password"
              maxLength={8}
              value={pin}
              placeholder={
                modal?.mode === 'edit'
                  ? it.settings.operators.modal.pinPlaceholderEdit
                  : it.settings.operators.modal.pinPlaceholderCreate
              }
              onChange={(event) => {
                const digitsOnly = event.target.value.replace(/\D/g, '').slice(0, 8);
                setPin(digitsOnly);
              }}
            />
          </FormField>

          {modal?.mode === 'edit' && modal.operator !== null && isLockedOut(modal.operator) ? (
            <div className="settings-unlock-box">
              <span className="settings-subtext">
                {modal.operator.lockedUntil !== null
                  ? it.settings.operators.lockedUntilInfo(
                      formatDateTimeRome(modal.operator.lockedUntil),
                    )
                  : it.settings.operators.statusLocked}
              </span>
              <Button
                type="button"
                variant="danger"
                size="sm"
                disabled={saving}
                onClick={() => {
                  void handleModalUnlock();
                }}
              >
                <IconLock size={16} />
                {it.settings.operators.modal.unlockNowButton}
              </Button>
            </div>
          ) : null}
        </form>
      </Modal>
    </div>
  );
}

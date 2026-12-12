import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import type { OperatorView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { OperatorsSection } from './OperatorsSection';
import * as settingsApi from './settingsApi';

const ADMIN_OP: OperatorView = {
  id: 'op-admin',
  name: 'Max',
  role: 'Admin',
  isEnabled: true,
  failedAttempts: 0,
  lockedUntil: null,
  createdAt: '2026-12-01T10:00:00Z',
};

const LOCKED_OP: OperatorView = {
  id: 'op-luca',
  name: 'Luca',
  role: 'Operator',
  isEnabled: true,
  failedAttempts: 5,
  lockedUntil: '2099-12-31T23:59:00Z',
  createdAt: '2026-12-01T10:00:00Z',
};

describe('OperatorsSection (PN-14, SC-14)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('valida PIN 6-8 cifre (rifiuta 4 cifre, accetta 6 cifre) e crea operatore', async () => {
    vi.spyOn(settingsApi, 'getOperators').mockResolvedValue([ADMIN_OP]);
    const createSpy = vi.spyOn(settingsApi, 'createOperator').mockResolvedValue({
      id: 'op-new',
      name: 'Giulia',
      role: 'Operator',
      isEnabled: true,
      failedAttempts: 0,
      lockedUntil: null,
      createdAt: '2026-12-12T12:00:00Z',
    });
    const onFeedback = vi.fn();

    render(<OperatorsSection onFeedback={onFeedback} />);

    expect(await screen.findByText('Max')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.addButton }));

    const nameInput = screen.getByLabelText(new RegExp(it.settings.operators.modal.nameLabel));
    const pinInput = screen.getByLabelText(
      new RegExp(it.settings.operators.modal.pinLabelCreate.replace(/[()]/g, '\\$&')),
    );
    expect(pinInput).toHaveAttribute('type', 'password');

    fireEvent.change(nameInput, { target: { value: 'Giulia' } });
    fireEvent.change(pinInput, { target: { value: '1234' } });
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.modal.saveCreate }));

    expect(
      await screen.findByText(it.settings.operators.modal.validation.pinInvalid),
    ).toBeInTheDocument();
    expect(createSpy).not.toHaveBeenCalled();

    fireEvent.change(pinInput, { target: { value: '123456' } });
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.modal.saveCreate }));

    await waitFor(() => {
      expect(createSpy).toHaveBeenCalledWith({
        name: 'Giulia',
        pin: '123456',
        role: 'Operator',
      });
    });
    expect(await screen.findByText('Giulia')).toBeInTheDocument();
  });

  test('gestisce 409 Conflict su disabilitazione ultimo Admin e permette sblocco operatore', async () => {
    vi.spyOn(settingsApi, 'getOperators').mockResolvedValue([ADMIN_OP, LOCKED_OP]);
    const updateSpy = vi
      .spyOn(settingsApi, 'updateOperator')
      .mockRejectedValueOnce(
        new ApiError({
          status: 409,
          message: "Impossibile disabilitare l'ultimo amministratore attivo.",
        }),
      )
      .mockResolvedValueOnce({
        ...LOCKED_OP,
        failedAttempts: 0,
        lockedUntil: null,
      });
    const onFeedback = vi.fn();

    render(<OperatorsSection onFeedback={onFeedback} />);

    expect(await screen.findByText('Max')).toBeInTheDocument();
    const editButton = screen.getAllByRole('button', { name: it.settings.operators.editButton })[0];
    expect(editButton).toBeDefined();
    if (editButton !== undefined) {
      fireEvent.click(editButton);
    }

    const enabledCheckbox = screen.getByRole('checkbox');
    fireEvent.click(enabledCheckbox);
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.modal.saveEdit }));

    expect(
      await screen.findByText("Impossibile disabilitare l'ultimo amministratore attivo."),
    ).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: it.settings.cancel }));

    // Sblocco rapido dell'operatore bloccato
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.unlockButton }));

    await waitFor(() => {
      expect(updateSpy).toHaveBeenLastCalledWith('op-luca', { unlock: true });
    });
    expect(onFeedback).toHaveBeenCalledWith('info', it.settings.operators.unlockedFeedback('Luca'));
  });
});

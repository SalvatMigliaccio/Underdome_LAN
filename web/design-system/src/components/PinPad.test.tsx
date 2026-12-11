import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { PinPad, type PinPadLabels } from '../index';

const labels: PinPadLabels = {
  groupLabel: 'Tastierino PIN operatore',
  statusLabel: (entered, max) => `${String(entered)} cifre inserite su ${String(max)}`,
  backspace: 'Cancella',
  submit: 'Invia',
};

describe('PN-14 / SC-14 PinPad', () => {
  it('accetta click su 1,2,3,4,5,6 + Invia senza mai esporre il PIN nel DOM', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    const { container } = render(<PinPad maxLength={8} labels={labels} onSubmit={onSubmit} />);

    for (const digit of ['1', '2', '3', '4', '5', '6']) {
      await user.click(screen.getByRole('button', { name: digit }));
    }

    expect(container.innerHTML).not.toContain('123456');
    const dotsElement = container.querySelector('.ud-pinpad__dots');
    const statusElement = container.querySelector('.ud-sr-only');
    expect(dotsElement?.textContent ?? '').not.toContain('123456');
    expect(statusElement?.textContent ?? '').not.toContain('123456');
    expect(container.querySelectorAll('.ud-pinpad__dot--filled')).toHaveLength(6);

    for (const el of container.querySelectorAll('*')) {
      for (const attr of Array.from(el.attributes)) {
        expect(attr.value).not.toContain('123456');
      }
    }

    await user.click(screen.getByRole('button', { name: 'Invia' }));
    expect(onSubmit).toHaveBeenCalledTimes(1);
    expect(onSubmit).toHaveBeenCalledWith('123456');
  });

  it('non espone mai un PIN non sequenziale in textContent o innerHTML', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    const { container } = render(<PinPad maxLength={8} labels={labels} onSubmit={onSubmit} />);

    for (const digit of ['2', '5', '8', '0', '4', '9']) {
      await user.click(screen.getByRole('button', { name: digit }));
    }

    expect(container.innerHTML).not.toContain('258049');
    expect(container.textContent).not.toContain('258049');

    await user.click(screen.getByRole('button', { name: 'Invia' }));
    expect(onSubmit).toHaveBeenCalledWith('258049');
  });

  it('accetta input da tastiera fisica 9,8,7,6,5,4 + Backspace + Enter', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    const { container } = render(<PinPad maxLength={8} labels={labels} onSubmit={onSubmit} />);

    await user.keyboard('987654{Backspace}{Enter}');

    expect(onSubmit).toHaveBeenCalledTimes(1);
    expect(onSubmit).toHaveBeenCalledWith('98765');
    expect(container.innerHTML).not.toContain('98765');
  });

  it('rispetta minLength, maxLength, resetKey e stato disabled', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    const { container, rerender } = render(
      <PinPad minLength={6} maxLength={6} resetKey={0} labels={labels} onSubmit={onSubmit} />,
    );

    const submitButton = screen.getByRole('button', { name: 'Invia' });
    expect(submitButton).toBeDisabled();

    await user.keyboard('12345');
    expect(submitButton).toBeDisabled();
    await user.keyboard('{Enter}');
    expect(onSubmit).not.toHaveBeenCalled();

    await user.keyboard('678');
    expect(container.querySelectorAll('.ud-pinpad__dot--filled')).toHaveLength(6);
    expect(submitButton).toBeEnabled();
    await user.keyboard('{Enter}');
    expect(onSubmit).toHaveBeenCalledWith('123456');

    rerender(
      <PinPad minLength={6} maxLength={6} resetKey={1} labels={labels} onSubmit={onSubmit} />,
    );
    expect(container.querySelectorAll('.ud-pinpad__dot--filled')).toHaveLength(0);

    onSubmit.mockClear();
    rerender(
      <PinPad
        minLength={6}
        maxLength={6}
        resetKey={1}
        disabled
        labels={labels}
        onSubmit={onSubmit}
      />,
    );
    await user.keyboard('123456{Enter}');
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it('non intercetta la tastiera quando il focus è in un campo input esterno', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    const { container } = render(
      <div>
        <input aria-label="Note" />
        <PinPad labels={labels} onSubmit={onSubmit} />
      </div>,
    );

    const externalInput = screen.getByLabelText('Note');
    await user.click(externalInput);
    await user.keyboard('123456{Enter}');

    expect(externalInput).toHaveValue('123456');
    expect(container.querySelectorAll('.ud-pinpad__dot--filled')).toHaveLength(0);
    expect(onSubmit).not.toHaveBeenCalled();
  });
});

import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import {
  DataTable,
  FormField,
  Modal,
  PanelHeader,
  PinPad,
  type PanelNavTab,
  type PinPadLabels,
} from '../index';

const pinLabels: PinPadLabels = {
  groupLabel: 'Tastierino PIN operatore',
  statusLabel: (entered, max) => `${String(entered)} cifre inserite su ${String(max)}`,
  backspace: 'Cancella',
  submit: 'Invia',
};

describe('QA Piano 022 – PN-14 / SC-14 PinPad casi limite', () => {
  it('il pulsante Cancella rimuove l ultima cifra, aggiorna onChangeLength e si disabilita a lunghezza 0', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();
    const onChangeLength = vi.fn();

    render(
      <PinPad
        minLength={2}
        maxLength={4}
        labels={pinLabels}
        onSubmit={onSubmit}
        onChangeLength={onChangeLength}
      />,
    );

    const backspaceButton = screen.getByRole('button', { name: 'Cancella' });
    expect(backspaceButton).toBeDisabled();

    await user.click(screen.getByRole('button', { name: '4' }));
    await user.click(screen.getByRole('button', { name: '7' }));
    expect(backspaceButton).toBeEnabled();

    await user.click(backspaceButton);
    await user.click(screen.getByRole('button', { name: '9' }));
    await user.click(screen.getByRole('button', { name: 'Invia' }));

    expect(onSubmit).toHaveBeenCalledTimes(1);
    expect(onSubmit).toHaveBeenCalledWith('49');
    expect(onChangeLength).toHaveBeenLastCalledWith(2);

    await user.click(backspaceButton);
    await user.click(backspaceButton);
    expect(backspaceButton).toBeDisabled();
    expect(onChangeLength).toHaveBeenLastCalledWith(0);
  });

  it('premere Enter dopo aver cliccato cifre con il mouse non duplica la cifra del tasto a fuoco', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    render(<PinPad minLength={4} maxLength={6} labels={pinLabels} onSubmit={onSubmit} />);

    await user.click(screen.getByRole('button', { name: '1' }));
    await user.click(screen.getByRole('button', { name: '2' }));
    await user.click(screen.getByRole('button', { name: '3' }));
    await user.click(screen.getByRole('button', { name: '4' }));
    await user.keyboard('{Enter}');

    expect(onSubmit).toHaveBeenCalledTimes(1);
    expect(onSubmit).toHaveBeenCalledWith('1234');
  });

  it('ignora tasti non numerici e scorciatoie con modificatori e non espone mai il PIN inserito da tastiera', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    const { container } = render(
      <PinPad minLength={4} maxLength={6} labels={pinLabels} onSubmit={onSubmit} />,
    );

    await user.keyboard('a{Control>}1{/Control}{Alt>}2{/Alt}7391');

    expect(container.innerHTML).not.toContain('7391');
    expect(container.textContent).not.toContain('7391');
    for (const element of container.querySelectorAll('*')) {
      for (const attr of Array.from(element.attributes)) {
        expect(attr.value).not.toContain('7391');
      }
    }

    await user.keyboard('{Enter}');
    expect(onSubmit).toHaveBeenCalledTimes(1);
    expect(onSubmit).toHaveBeenCalledWith('7391');
  });

  it('quando disabled=true tutti i 12 pulsanti sono disabilitati e non inviano click', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();

    render(<PinPad disabled labels={pinLabels} onSubmit={onSubmit} />);

    const buttons = screen.getAllByRole('button');
    expect(buttons).toHaveLength(12);
    for (const btn of buttons) {
      expect(btn).toBeDisabled();
    }

    await user.click(screen.getByRole('button', { name: '5' }));
    await user.keyboard('5555{Enter}');
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it('resetKey azzera il PIN e notifica onChangeLength(0)', async () => {
    const user = userEvent.setup();
    const onSubmit = vi.fn();
    const onChangeLength = vi.fn();

    const { rerender } = render(
      <PinPad
        resetKey="attempt-1"
        labels={pinLabels}
        onSubmit={onSubmit}
        onChangeLength={onChangeLength}
      />,
    );

    await user.keyboard('8246');
    expect(onChangeLength).toHaveBeenLastCalledWith(4);

    rerender(
      <PinPad
        resetKey="attempt-2"
        labels={pinLabels}
        onSubmit={onSubmit}
        onChangeLength={onChangeLength}
      />,
    );

    expect(onChangeLength).toHaveBeenLastCalledWith(0);
    await user.keyboard('{Enter}');
    expect(onSubmit).not.toHaveBeenCalled();
  });
});

describe('QA Piano 022 – PN-15 Modal casi limite', () => {
  it('non renderizza nulla quando open=false', () => {
    const { container } = render(
      <Modal open={false} title="Nascosta" closeLabel="Chiudi" onClose={vi.fn()}>
        <p>Corpo</p>
      </Modal>,
    );

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(container.firstChild).toBeNull();
  });

  it('rispetta closeOnEscape=false e closeOnBackdrop=false e le classi size', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();

    const { container, rerender } = render(
      <Modal
        open
        size="sm"
        title="Conferma"
        closeLabel="Chiudi"
        closeOnEscape={false}
        closeOnBackdrop={false}
        onClose={onClose}
      >
        <p>Corpo</p>
      </Modal>,
    );

    const dialog = screen.getByRole('dialog', { name: 'Conferma' });
    expect(dialog).toHaveClass('ud-modal--sm');
    expect(container.querySelector('.ud-modal__footer')).toBeNull();

    await user.keyboard('{Escape}');
    const backdrop = container.querySelector('.ud-modal-backdrop');
    expect(backdrop).not.toBeNull();
    if (backdrop !== null) {
      await user.click(backdrop);
    }
    expect(onClose).not.toHaveBeenCalled();

    rerender(
      <Modal
        open
        size="lg"
        title="Conferma"
        closeLabel="Chiudi"
        footer={<button type="button">OK</button>}
        onClose={onClose}
      >
        <p>Corpo</p>
      </Modal>,
    );

    expect(screen.getByRole('dialog')).toHaveClass('ud-modal--lg');
    expect(container.querySelector('.ud-modal__footer')).not.toBeNull();
  });

  it('ripristina il focus al trigger anche chiudendo dal pulsante X', async () => {
    const user = userEvent.setup();

    function Harness() {
      const [open, setOpen] = useState(false);
      return (
        <div>
          <button
            type="button"
            onClick={() => {
              setOpen(true);
            }}
          >
            Trigger
          </button>
          <Modal
            open={open}
            title="Titolo"
            closeLabel="Chiudi modale"
            onClose={() => {
              setOpen(false);
            }}
          >
            <p>Contenuto</p>
          </Modal>
        </div>
      );
    }

    render(<Harness />);
    const trigger = screen.getByRole('button', { name: 'Trigger' });
    await user.click(trigger);
    expect(screen.getByRole('dialog')).toHaveFocus();

    await user.click(screen.getByRole('button', { name: 'Chiudi modale' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });
});

describe('QA Piano 022 – PN-15 / NF-10 FormField, PanelHeader e DataTable casi limite', () => {
  it('FormField supporta la render-prop passando id, aria-describedby e aria-invalid', () => {
    render(
      <FormField label="Tariffa" helpText="In euro all ora" error="Valore non valido">
        {(controlProps) => <input className="ud-input" {...controlProps} />}
      </FormField>,
    );

    const input = screen.getByLabelText('Tariffa');
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input.getAttribute('aria-describedby')).toContain('-help');
    expect(input.getAttribute('aria-describedby')).toContain('-error');
  });

  it('PanelHeader non mostra badge quando badge è 0 o assente', () => {
    const tabs: readonly PanelNavTab[] = [
      { id: 'a', label: 'POSTAZIONI', badge: 0, badgeLabel: '0 richieste' },
      { id: 'b', label: 'CASSA' },
    ];

    const { container } = render(
      <PanelHeader
        title="PANNELLO"
        navLabel="Navigazione"
        tabs={tabs}
        activeTabId="a"
        onSelectTab={vi.fn()}
      />,
    );

    expect(container.querySelector('.ud-panel-header__badge')).toBeNull();
  });

  it('DataTable gestisce caption visibile e caption assente', () => {
    const { container, rerender } = render(
      <DataTable caption="Sessioni di oggi">
        <tbody>
          <tr>
            <td>PC 01</td>
          </tr>
        </tbody>
      </DataTable>,
    );

    const caption = container.querySelector('caption');
    expect(caption).toHaveClass('ud-table__caption');
    expect(caption).toHaveTextContent('Sessioni di oggi');

    rerender(
      <DataTable>
        <tbody>
          <tr>
            <td>PC 01</td>
          </tr>
        </tbody>
      </DataTable>,
    );

    expect(container.querySelector('caption')).toBeNull();
  });
});

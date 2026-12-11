import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { Button, Modal } from '../index';

function ModalHarness() {
  const [open, setOpen] = useState(false);

  return (
    <div>
      <Button
        onClick={() => {
          setOpen(true);
        }}
      >
        Apri modale
      </Button>
      <Modal
        open={open}
        title="Aggiungi gioco"
        closeLabel="Chiudi"
        onClose={() => {
          setOpen(false);
        }}
        footer={
          <Button
            variant="ghost"
            onClick={() => {
              setOpen(false);
            }}
          >
            Annulla
          </Button>
        }
      >
        <p>Contenuto della modale</p>
      </Modal>
    </div>
  );
}

describe('PN-15 Modal accessibile', () => {
  it('espone role="dialog", aria-modal="true", aria-labelledby e chiude con Escape ripristinando il focus', async () => {
    const user = userEvent.setup();
    render(<ModalHarness />);

    const trigger = screen.getByRole('button', { name: 'Apri modale' });
    await user.click(trigger);

    const dialog = screen.getByRole('dialog', { name: 'Aggiungi gioco' });
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    const labelledBy = dialog.getAttribute('aria-labelledby');
    expect(labelledBy).toBeTruthy();
    expect(document.getElementById(labelledBy ?? '')).toHaveTextContent('Aggiungi gioco');

    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });

  it('chiude al click sul pulsante X e sul backdrop ma non cliccando dentro il contenuto', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();

    const { container } = render(
      <Modal open title="Dettagli" closeLabel="Chiudi finestra" onClose={onClose}>
        <p>Testo interno</p>
      </Modal>,
    );

    await user.click(screen.getByText('Testo interno'));
    expect(onClose).not.toHaveBeenCalled();

    const closeButton = screen.getByRole('button', { name: 'Chiudi finestra' });
    expect(closeButton).toHaveClass('ud-modal__close');
    await user.click(closeButton);
    expect(onClose).toHaveBeenCalledTimes(1);

    const backdrop = container.querySelector('.ud-modal-backdrop');
    expect(backdrop).not.toBeNull();
    if (backdrop !== null) {
      await user.click(backdrop);
    }
    expect(onClose).toHaveBeenCalledTimes(2);
  });
});

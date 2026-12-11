import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { DataTable, FormField, Select, TextArea, TextInput } from '../index';

describe('PN-15 FormField, Input, Select, TextArea e DataTable', () => {
  it('collega label, testo di aiuto ed errore tramite aria-describedby e aria-invalid', () => {
    render(
      <FormField
        label="Eseguibile del gioco"
        helpText="Serve a riconoscere il gioco in esecuzione."
        error="Campo obbligatorio per i giochi."
        required
      >
        <TextInput placeholder="gioco.exe" />
      </FormField>,
    );

    const input = screen.getByLabelText(/Eseguibile del gioco/i);
    expect(input.tagName).toBe('INPUT');
    expect(input).toHaveClass('ud-input', 'ud-input--invalid');
    expect(input).toHaveAttribute('aria-invalid', 'true');

    const describedBy = input.getAttribute('aria-describedby') ?? '';
    const ids = describedBy.split(' ');
    expect(ids).toHaveLength(2);

    const helpElement = document.getElementById(ids[0] ?? '');
    const errorElement = document.getElementById(ids[1] ?? '');
    expect(helpElement).toHaveTextContent('Serve a riconoscere il gioco in esecuzione.');
    expect(errorElement).toHaveTextContent('Campo obbligatorio per i giochi.');
    expect(errorElement).toHaveAttribute('role', 'alert');
  });

  it('Select e TextArea usano elementi nativi con classi touch e associazione label', () => {
    render(
      <>
        <FormField label="Launcher">
          <Select defaultValue="steam">
            <option value="steam">Steam</option>
            <option value="epic">Epic Games</option>
          </Select>
        </FormField>
        <FormField label="Descrizione breve">
          <TextArea placeholder="Una riga" />
        </FormField>
      </>,
    );

    const select = screen.getByLabelText('Launcher');
    expect(select.tagName).toBe('SELECT');
    expect(select).toHaveClass('ud-select');

    const textarea = screen.getByLabelText('Descrizione breve');
    expect(textarea.tagName).toBe('TEXTAREA');
    expect(textarea).toHaveClass('ud-textarea');
  });

  it('DataTable wrappa una <table> nativa con scroll orizzontale e caption opzionale', () => {
    const { container } = render(
      <DataTable caption="Elenco catalogo" captionHidden>
        <thead>
          <tr>
            <th>NOME</th>
            <th>TIPO</th>
          </tr>
        </thead>
        <tbody>
          <tr>
            <td>Fortnite</td>
            <td>Gioco</td>
          </tr>
        </tbody>
      </DataTable>,
    );

    expect(container.querySelector('.ud-table-wrap')).not.toBeNull();
    const table = screen.getByRole('table', { name: 'Elenco catalogo' });
    expect(table).toHaveClass('ud-table');
    expect(screen.getByText('Fortnite')).toBeInTheDocument();
  });
});

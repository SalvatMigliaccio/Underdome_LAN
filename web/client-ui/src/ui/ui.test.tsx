import { act, render, renderHook, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import { NOTICE_VISIBLE_MS } from '../config';
import { ControllerLegend } from './ControllerLegend';
import { Notice } from './Notice';
import { useNotice } from './useNotice';

describe('FE-05 legenda del controller', () => {
  test('voci con il simbolo del tasto e testo facoltativo a destra', () => {
    render(
      <ControllerLegend
        items={[
          { glyph: 'A', label: 'Gioca' },
          { glyph: 'B', label: 'Indietro' },
          { glyph: 'LB RB', label: 'Cambia sezione' },
          { glyph: 'START', label: 'Menu sessione' },
        ]}
        aside="Chiama lo staff dal menu sessione"
      />,
    );
    const items = screen.getAllByRole('listitem');
    expect(items.map((i) => i.textContent)).toEqual([
      'AGioca',
      'BIndietro',
      'LB RBCambia sezione',
      'STARTMenu sessione',
    ]);
    expect(items[0]?.querySelector('[data-glyph="A"]')).toHaveClass('ud-legend__glyph--A');
    expect(items[1]?.querySelector('[data-glyph="B"]')).toHaveClass('ud-legend__glyph--B');
    expect(items[2]?.querySelector('[data-glyph="LB RB"]')).toHaveClass('ud-legend__glyph--box');
    expect(screen.getByText('Chiama lo staff dal menu sessione')).toBeInTheDocument();
  });
});

describe('avviso temporaneo', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  test('scompare dopo NOTICE_VISIBLE_MS; un avviso nuovo riparte da capo', () => {
    const { result } = renderHook(() => useNotice());
    act(() => {
      result.current.showNotice('error', 'Errore A');
    });
    expect(result.current.notice).toMatchObject({ tone: 'error', text: 'Errore A' });
    act(() => {
      vi.advanceTimersByTime(NOTICE_VISIBLE_MS - 1000);
      result.current.showNotice('ok', 'Fatto');
    });
    act(() => {
      vi.advanceTimersByTime(NOTICE_VISIBLE_MS - 1);
    });
    expect(result.current.notice).toMatchObject({ tone: 'ok', text: 'Fatto' });
    act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(result.current.notice).toBeNull();
  });

  test('errore con ruolo alert e stile hazard, conferma con ruolo status', () => {
    const { rerender } = render(<Notice notice={{ id: 1, tone: 'error', text: 'Errore' }} />);
    expect(screen.getByRole('alert')).toHaveClass('ud-notice--error');
    rerender(<Notice notice={{ id: 2, tone: 'ok', text: 'Fatto' }} />);
    expect(screen.getByRole('status')).toHaveClass('ud-notice--ok');
    rerender(<Notice notice={null} />);
    expect(screen.queryByRole('status')).toBeNull();
  });
});

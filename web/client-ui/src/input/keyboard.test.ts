import { describe, expect, it } from 'vitest';
import { keyToAction } from './keyboard';

describe('FE-06 tastiera', () => {
  it('frecce, Invio, spazio, Esc, PagSu/PagGiù', () => {
    expect(keyToAction({ key: 'ArrowUp' })).toBe('up');
    expect(keyToAction({ key: 'ArrowDown' })).toBe('down');
    expect(keyToAction({ key: 'ArrowLeft' })).toBe('left');
    expect(keyToAction({ key: 'ArrowRight' })).toBe('right');
    expect(keyToAction({ key: 'Enter' })).toBe('confirm');
    expect(keyToAction({ key: ' ' })).toBe('confirm');
    expect(keyToAction({ key: 'Escape' })).toBe('back');
    expect(keyToAction({ key: 'PageUp' })).toBe('prevSection');
    expect(keyToAction({ key: 'PageDown' })).toBe('nextSection');
  });

  it('altri tasti, modificatori e ripetizione dei pulsanti non sono della navigazione', () => {
    expect(keyToAction({ key: 'a' })).toBeNull();
    expect(keyToAction({ key: 'Tab' })).toBeNull();
    expect(keyToAction({ key: 'toString' })).toBeNull();
    expect(keyToAction({ key: 'ArrowUp', altKey: true })).toBeNull();
    expect(keyToAction({ key: 'Enter', ctrlKey: true })).toBeNull();
    expect(keyToAction({ key: 'Enter', repeat: true })).toBeNull();
    expect(keyToAction({ key: 'ArrowDown', repeat: true })).toBe('down');
  });
});

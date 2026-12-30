import { act, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { Stage } from './Stage';
import { stageTransform, transformCss } from './stageScale';

const original = { width: window.innerWidth, height: window.innerHeight };

function setWindow(width: number, height: number): void {
  Object.defineProperty(window, 'innerWidth', { value: width, configurable: true });
  Object.defineProperty(window, 'innerHeight', { value: height, configurable: true });
}

afterEach(() => {
  setWindow(original.width, original.height);
});

describe('FE-03 palco 1920×1080 scalabile', () => {
  it.each([
    [1920, 1080, 'translate(0px, 0px) scale(1)'],
    [2560, 1440, 'translate(0.03px, 0.02px) scale(1.3333)'],
    [1280, 720, 'translate(-0.03px, -0.02px) scale(0.6667)'],
    [1920, 1200, 'translate(0px, 60px) scale(1)'],
    [2560, 1080, 'translate(320px, 0px) scale(1)'],
  ])('%i×%i -> %s', (width, height, css) => {
    expect(transformCss(stageTransform(width, height))).toBe(css);
  });

  it('a 2560×1440 il testo minimo di 18 px diventa 24 px', () => {
    expect(Math.round(18 * stageTransform(2560, 1440).scale)).toBe(24);
  });

  it('il palco applica la scala e la ricalcola al ridimensionamento', () => {
    setWindow(1920, 1200);
    render(
      <Stage>
        <p>contenuto</p>
      </Stage>,
    );
    const canvas = screen.getByTestId('stage-canvas');
    expect(canvas.style.transform).toBe('translate(0px, 60px) scale(1)');
    act(() => {
      setWindow(2560, 1440);
      window.dispatchEvent(new Event('resize'));
    });
    expect(canvas.style.transform).toContain('scale(1.3333)');
  });
});

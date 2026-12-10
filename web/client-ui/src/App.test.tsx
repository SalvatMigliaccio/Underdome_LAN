import { render, screen } from '@testing-library/react';
import { describe, expect, it as test } from 'vitest';
import { App } from './App';
import { it } from './i18n/it';

describe('NF-10 testi della postazione da risorse', () => {
  test('mostra il titolo preso da i18n/it.ts', () => {
    render(<App />);
    expect(screen.getByRole('heading', { name: it.appTitle })).toBeInTheDocument();
    expect(screen.getByText(it.placeholder)).toBeInTheDocument();
  });
});

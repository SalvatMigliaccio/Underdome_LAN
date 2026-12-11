import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import * as DesignSystem from './index';

const readBuffer = (relative: string): Buffer =>
  readFileSync(fileURLToPath(new URL(relative, import.meta.url)));

const readText = (relative: string): string =>
  readFileSync(fileURLToPath(new URL(relative, import.meta.url)), 'utf8');

describe('QA Piano 022 – FE-01 / PN-15 / PN-16 / SC-13 verifiche statiche e contratti', () => {
  it('FE-01 / PN-16: web/design-system/src/tokens.css coincide byte-per-byte con docs/design/tokens.css (inclusi fine riga)', () => {
    const pkgTokens = readBuffer('./tokens.css');
    const docsTokens = readBuffer('../../../docs/design/tokens.css');

    expect(pkgTokens.byteLength).toBeGreaterThan(0);
    expect(pkgTokens.equals(docsTokens)).toBe(true);
  });

  it('FE-01 / PN-15 / Q53: definisce esattamente i 4 token Q53 con i valori concordati', () => {
    const tokensCss = readText('./tokens.css');

    expect(tokensCss).toMatch(/--ud-touch-min:\s*44px;/);
    expect(tokensCss).toMatch(/--ud-backdrop:\s*rgba\(0,\s*0,\s*0,\s*\.7\);/);
    expect(tokensCss).toMatch(/--ud-ring-yellow:\s*rgba\(244,\s*221,\s*22,\s*\.5\);/);
    expect(tokensCss).toMatch(/--ud-ring-yellow-fade:\s*rgba\(244,\s*221,\s*22,\s*0\);/);
  });

  it('FE-01 / PN-16: package.json esporta gli entrypoint CSS e base.css importa fonts, tokens e components', () => {
    const pkg = JSON.parse(readText('../package.json')) as {
      exports?: Record<string, string>;
    };
    expect(pkg.exports).toMatchObject({
      '.': './src/index.ts',
      './tokens.css': './src/tokens.css',
      './base.css': './src/base.css',
      './fonts.css': './src/fonts.css',
      './components.css': './src/components.css',
    });

    const baseCss = readText('./base.css');
    expect(baseCss).toContain("@import './fonts.css';");
    expect(baseCss).toContain("@import './tokens.css';");
    expect(baseCss).toContain("@import './components.css';");
  });

  it('PN-15: ogni selettore interattivo in components.css impone target touch >= 44px', () => {
    const css = readText('./components.css');

    // Verifica che ciascun blocco di regola interattivo dichiari min-height >= 44px (var(--ud-touch-min) o >= 56px).
    const interactiveExpectations: readonly [string, RegExp][] = [
      ['.ud-btn', /\.ud-btn\s*\{[^}]*min-height:\s*var\(--ud-touch-min\);/s],
      ['.ud-btn--sm', /\.ud-btn--sm\s*\{[^}]*min-height:\s*var\(--ud-touch-min\);/s],
      [
        '.ud-btn--icon',
        /\.ud-btn--icon\s*\{[^}]*min-width:\s*var\(--ud-touch-min\);[^}]*min-height:\s*var\(--ud-touch-min\);/s,
      ],
      [
        '.ud-panel-header__tab',
        /\.ud-panel-header__tab\s*\{[^}]*min-height:\s*var\(--ud-touch-min\);/s,
      ],
      [
        '.ud-modal__close',
        /\.ud-modal__close\s*\{[^}]*min-width:\s*var\(--ud-touch-min\);[^}]*min-height:\s*var\(--ud-touch-min\);/s,
      ],
      [
        '.ud-input / .ud-select / .ud-textarea',
        /\.ud-input,\s*\.ud-select,\s*\.ud-textarea\s*\{[^}]*min-height:\s*var\(--ud-touch-min\);/s,
      ],
      ['.ud-pinpad__key', /\.ud-pinpad__key\s*\{[^}]*min-width:\s*56px;[^}]*min-height:\s*56px;/s],
    ];

    for (const [, pattern] of interactiveExpectations) {
      expect(css).toMatch(pattern);
    }
  });

  it('PN-15 / FE-01: prefers-reduced-motion disattiva tutte le animazioni definite in components.css', () => {
    const css = readText('./components.css');
    const reducedMotionMatch =
      /@media\s*\(prefers-reduced-motion:\s*reduce\)\s*\{([\s\S]*?)\n\}/.exec(css);
    expect(reducedMotionMatch).not.toBeNull();

    const reducedMotionBlock = reducedMotionMatch?.[1] ?? '';
    expect(reducedMotionBlock).toContain('.ud-ring');
    expect(reducedMotionBlock).toContain('.ud-modal');
    expect(reducedMotionBlock).toContain('.ud-btn__spinner');
    expect(reducedMotionBlock).toContain('animation: none');
  });

  it('FE-01 / PN-16: index.ts esporta tutti i componenti e le 24 icone previste dal §5.2 del piano 022', () => {
    const expectedExports = [
      'UnderdomeLogo',
      'underdomeLogoUrl',
      'HazardStripe',
      'SectionHeading',
      'Button',
      'StatusBadge',
      'Card',
      'PanelHeader',
      'Modal',
      'FormField',
      'TextInput',
      'Select',
      'TextArea',
      'DataTable',
      'PinPad',
      'IconMore',
      'IconClose',
      'IconLock',
      'IconLogout',
      'IconBell',
      'IconVolumeOn',
      'IconVolumeOff',
      'IconPower',
      'IconBolt',
      'IconPlay',
      'IconPause',
      'IconStop',
      'IconWrench',
      'IconUpload',
      'IconCheck',
      'IconAlert',
      'IconWifiOff',
      'IconDownload',
      'IconArrowUp',
      'IconArrowDown',
      'IconPlus',
      'IconTrash',
      'IconEdit',
      'IconCopy',
    ] as const;

    const exportedRecord: Record<string, unknown> = DesignSystem;
    for (const name of expectedExports) {
      expect(exportedRecord[name], `Export mancante: ${name}`).toBeDefined();
    }
  });
});

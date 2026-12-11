import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import {
  Button,
  Card,
  HazardStripe,
  IconAlert,
  IconArrowDown,
  IconArrowUp,
  IconBell,
  IconBolt,
  IconCheck,
  IconClose,
  IconCopy,
  IconDownload,
  IconEdit,
  IconLock,
  IconLogout,
  IconMore,
  IconPause,
  IconPlay,
  IconPlus,
  IconPower,
  IconStop,
  IconTrash,
  IconUpload,
  IconVolumeOff,
  IconVolumeOn,
  IconWifiOff,
  IconWrench,
  SectionHeading,
  StatusBadge,
  UnderdomeLogo,
  type ButtonVariant,
  type StatusTone,
} from '../index';

const allVariants: readonly ButtonVariant[] = [
  'primary',
  'secondary',
  'ghost',
  'danger',
  'subtle',
  'chip',
  'chip-active',
];

const allTones: readonly StatusTone[] = [
  'phosphor',
  'accent',
  'muted',
  'yellow',
  'hazard',
  'slate',
];

const allIcons = [
  ['IconMore', IconMore],
  ['IconClose', IconClose],
  ['IconLock', IconLock],
  ['IconLogout', IconLogout],
  ['IconBell', IconBell],
  ['IconVolumeOn', IconVolumeOn],
  ['IconVolumeOff', IconVolumeOff],
  ['IconPower', IconPower],
  ['IconBolt', IconBolt],
  ['IconPlay', IconPlay],
  ['IconPause', IconPause],
  ['IconStop', IconStop],
  ['IconWrench', IconWrench],
  ['IconUpload', IconUpload],
  ['IconCheck', IconCheck],
  ['IconAlert', IconAlert],
  ['IconWifiOff', IconWifiOff],
  ['IconDownload', IconDownload],
  ['IconArrowUp', IconArrowUp],
  ['IconArrowDown', IconArrowDown],
  ['IconPlus', IconPlus],
  ['IconTrash', IconTrash],
  ['IconEdit', IconEdit],
  ['IconCopy', IconCopy],
] as const;

describe('PN-15 / PN-16 Button e componenti base', () => {
  it.each(allVariants)('Button variante %s usa <button> nativo con classe touch', (variant) => {
    render(<Button variant={variant}>Azione</Button>);
    const button = screen.getByRole('button', { name: 'Azione' });
    expect(button.tagName).toBe('BUTTON');
    expect(button).toHaveAttribute('type', 'button');
    expect(button).toHaveClass('ud-btn', `ud-btn--${variant}`);
  });

  it('Button disabilitato o in loading blocca il click ed espone aria-busy', async () => {
    const user = userEvent.setup();
    const onClick = vi.fn();

    const { rerender } = render(
      <Button loading onClick={onClick}>
        Salva
      </Button>,
    );
    const button = screen.getByRole('button', { name: 'Salva' });
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute('aria-busy', 'true');
    await user.click(button);
    expect(onClick).not.toHaveBeenCalled();

    rerender(<Button onClick={onClick}>Salva</Button>);
    expect(button).not.toBeDisabled();
    expect(button).not.toHaveAttribute('aria-busy');
    await user.click(button);
    expect(onClick).toHaveBeenCalledTimes(1);
  });

  it.each(allTones)('StatusBadge tono %s mostra sempre etichetta testuale esplicita', (tone) => {
    render(<StatusBadge tone={tone} label={`STATO ${tone.toUpperCase()}`} />);
    const badge = screen.getByText(`STATO ${tone.toUpperCase()}`);
    expect(badge).toHaveClass('ud-badge', `ud-badge--${tone}`);
  });

  it('Card applica barra superiore per tono, bordo alert e anello pulsante', () => {
    const { container } = render(
      <Card topBarTone="yellow" border="alert" pulseRing>
        Contenuto richiesta
      </Card>,
    );
    const card = container.firstElementChild;
    expect(card).toHaveClass('ud-card', 'ud-card--border-alert', 'ud-ring');
    expect(container.querySelector('.ud-card__bar--yellow')).not.toBeNull();
    expect(screen.getByText('Contenuto richiesta')).toBeInTheDocument();
  });

  it('HazardStripe e SectionHeading e UnderdomeLogo renderizzano le varianti corrette', () => {
    const { container } = render(
      <>
        <HazardStripe size="sm" />
        <HazardStripe size="lg" />
        <SectionHeading level="h1" glow>
          Postazioni
        </SectionHeading>
        <UnderdomeLogo variant="login" alt="Logo Underdome" />
      </>,
    );

    expect(container.querySelector('.ud-hazard-stripe--sm')).toHaveAttribute('aria-hidden', 'true');
    expect(container.querySelector('.ud-hazard-stripe--lg')).toHaveAttribute('aria-hidden', 'true');

    const heading = screen.getByRole('heading', { level: 1, name: 'Postazioni' });
    expect(heading).toHaveClass('ud-section-heading--h1', 'ud-section-heading--glow');
    expect(heading.textContent).toContain('❯ ❯');

    const logo = screen.getByRole('img', { name: 'Logo Underdome' });
    expect(logo).toHaveClass('ud-logo', 'ud-logo--login');
  });

  it.each(allIcons)('icona SVG %s usa stroke currentColor e aria-hidden', (_name, Icon) => {
    const { container } = render(<Icon size={24} />);
    const svg = container.querySelector('svg');
    expect(svg).not.toBeNull();
    expect(svg).toHaveAttribute('stroke', 'currentColor');
    expect(svg).toHaveAttribute('stroke-width', '2');
    expect(svg).toHaveAttribute('aria-hidden', 'true');
  });
});

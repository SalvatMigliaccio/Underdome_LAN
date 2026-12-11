import underdomeLogoUrl from '../assets/underdome-logo.png';
import { cx } from './cx';

export type UnderdomeLogoVariant = 'panel' | 'kiosk' | 'login';

export interface UnderdomeLogoProps {
  variant?: UnderdomeLogoVariant;
  alt?: string;
  className?: string;
}

export { underdomeLogoUrl };

export function UnderdomeLogo({
  variant = 'panel',
  alt = "Underdome Gamer's Vault",
  className,
}: UnderdomeLogoProps) {
  return (
    <img
      src={underdomeLogoUrl}
      alt={alt}
      className={cx('ud-logo', `ud-logo--${variant}`, className)}
    />
  );
}

// Componenti condivisi del design system Underdome (FE-01, PN-15, PN-16, NF-10).
// Gli stili si importano da '@underdome/design-system/base.css'.

export { Button } from './components/Button';
export type { ButtonProps, ButtonSize, ButtonVariant } from './components/Button';

export { Card } from './components/Card';
export type { CardBorder, CardProps } from './components/Card';

export { DataTable } from './components/DataTable';
export type { DataTableProps } from './components/DataTable';

export { FormField } from './components/FormField';
export type { FormFieldControlProps, FormFieldProps } from './components/FormField';

export { HazardStripe } from './components/HazardStripe';
export type { HazardStripeProps, HazardStripeSize } from './components/HazardStripe';

export {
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
} from './components/Icons';
export type { IconProps } from './components/Icons';

export { Select, TextArea, TextInput } from './components/Input';
export type { SelectProps, TextAreaProps, TextInputProps } from './components/Input';

export { Modal } from './components/Modal';
export type { ModalProps, ModalSize } from './components/Modal';

export { PanelHeader } from './components/PanelHeader';
export type { PanelHeaderProps, PanelNavTab } from './components/PanelHeader';

export { PinPad } from './components/PinPad';
export type { PinPadLabels, PinPadProps } from './components/PinPad';

export { SectionHeading } from './components/SectionHeading';
export type { HeadingLevel, SectionHeadingProps } from './components/SectionHeading';

export { StatusBadge } from './components/StatusBadge';
export type { StatusBadgeProps, StatusTone } from './components/StatusBadge';

export { UnderdomeLogo, underdomeLogoUrl } from './components/UnderdomeLogo';
export type { UnderdomeLogoProps, UnderdomeLogoVariant } from './components/UnderdomeLogo';

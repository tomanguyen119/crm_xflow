import { EntityPicker, type EntityPickerProps } from './EntityPicker';

/** @deprecated kept for existing callers; same as {@link EntityPicker}. */
export type RemoteSelectProps<T> = EntityPickerProps<T>;
export const RemoteSelect = EntityPicker;

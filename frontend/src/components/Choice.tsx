import type React from "react";
import { Checkbox, Radio, Switch } from "@heroui/react";

type ChoiceProps = {
  children: React.ReactNode;
  className?: string;
};

/**
 * Radio with the full HeroUI v3 compound structure. Rendering only the root
 * produces a bare text row with no selection affordance, so every standalone
 * radio in the app goes through this component.
 */
export function RadioOption({
  children,
  className,
  ...props
}: ChoiceProps & Omit<React.ComponentProps<typeof Radio>, "children" | "className">) {
  return (
    <Radio {...props} className={className}>
      <Radio.Content>
        <Radio.Control>
          <Radio.Indicator />
        </Radio.Control>
        <span>{children}</span>
      </Radio.Content>
    </Radio>
  );
}

/**
 * Checkbox with the full HeroUI v3 compound structure. Table selection
 * checkboxes are excluded: those receive their state from the table slot.
 */
export function CheckboxOption({
  children,
  className,
  ...props
}: ChoiceProps & Omit<React.ComponentProps<typeof Checkbox>, "children" | "className">) {
  return (
    <Checkbox {...props} className={className}>
      <Checkbox.Content>
        <Checkbox.Control>
          <Checkbox.Indicator />
        </Checkbox.Control>
        <span>{children}</span>
      </Checkbox.Content>
    </Checkbox>
  );
}

/**
 * Switch with the full HeroUI v3 compound structure. SwitchField alone is
 * not interactive; the clickable target is Switch.Content, which also owns
 * the accessible label and the right-aligned control.
 */
export function SwitchOption({
  label,
  labelClassName,
  className,
  fullWidth = true,
  ...props
}: Omit<React.ComponentProps<typeof Switch>, "children" | "className"> & {
  className?: string;
  label: React.ReactNode;
  labelClassName?: string;
  fullWidth?: boolean;
}) {
  return (
    <Switch {...props} className={[fullWidth ? "w-full" : "w-auto", className].filter(Boolean).join(" ")}>
      <Switch.Content className={fullWidth ? "w-full justify-between" : "w-auto gap-2"}>
        <span className={labelClassName}>{label}</span>
        <Switch.Control>
          <Switch.Thumb />
        </Switch.Control>
      </Switch.Content>
    </Switch>
  );
}

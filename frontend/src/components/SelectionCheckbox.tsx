import { Checkbox } from "@heroui/react";

interface SelectionCheckboxProps {
  label: string;
  variant?: "secondary";
}

/**
 * HeroUI's Checkbox renders nothing clickable without its Content/Control
 * children. Table selection checkboxes need the full compound markup; a
 * self-closing <Checkbox slot="selection" /> produces an inert cell.
 */
export function SelectionCheckbox({ label, variant }: SelectionCheckboxProps) {
  return (
    <Checkbox aria-label={label} slot="selection" variant={variant}>
      <Checkbox.Content>
        <Checkbox.Control>
          <Checkbox.Indicator />
        </Checkbox.Control>
      </Checkbox.Content>
    </Checkbox>
  );
}

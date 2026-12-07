"use client"

import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"

export interface Option {
  value: string
  label: string
}

/** A shadcn Select from a list of options. */
export function SimpleSelect({
  options,
  value,
  onChange,
  className,
  size,
  disabled,
  name,
  id,
}: {
  options: Option[]
  value: string
  onChange: (value: string) => void
  className?: string
  size?: "sm" | "default"
  disabled?: boolean
  name?: string
  id?: string
}) {
  return (
    <Select
      items={options}
      value={value}
      onValueChange={(v) => onChange(v as string)}
      disabled={disabled}
      name={name}
    >
      <SelectTrigger size={size} className={className} id={id}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {options.map((o) => (
          <SelectItem key={o.value} value={o.value}>
            {o.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}

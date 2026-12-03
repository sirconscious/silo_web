"use client"

import {
  Area,
  AreaChart,
  CartesianGrid,
  Line,
  LineChart,
  ReferenceLine,
  XAxis,
  YAxis,
} from "recharts"

import {
  ChartContainer,
  ChartTooltip,
  ChartTooltipContent,
  type ChartConfig,
} from "@/components/ui/chart"
import { colors } from "@/components/monitor/colors"
import type { Point } from "@/components/monitor/history"
import { formatBytes, formatRate } from "@/lib/format"

// Live data: animations would replay on every second's update.
const live = { isAnimationActive: false, dot: false } as const

const timeAxis = (
  <XAxis
    dataKey="t"
    tickLine={false}
    axisLine={false}
    tickMargin={6}
    minTickGap={40}
    tickFormatter={(t: number) => `${t}s`}
  />
)

/** A tiny CPU line with no axes, for the overview cards. */
export function Sparkline({
  data,
  dataKey,
  color,
  max,
}: {
  data: object[]
  dataKey: string
  color: string
  max?: number
}) {
  const config = { [dataKey]: { label: dataKey, color } } satisfies ChartConfig
  return (
    <ChartContainer config={config} className="aspect-auto h-12 w-full">
      <AreaChart data={data} margin={{ top: 2, bottom: 0, left: 0, right: 0 }}>
        <YAxis hide domain={[0, (dataMax: number) => Math.max(dataMax, max ?? 1)]} />
        <Area
          dataKey={dataKey}
          type="monotone"
          stroke={color}
          fill={color}
          fillOpacity={0.2}
          strokeWidth={1.5}
          {...live}
        />
      </AreaChart>
    </ChartContainer>
  )
}

export function CpuChart({ data, limit }: { data: Point[]; limit: number }) {
  const config = { cpu: { label: "CPU", color: colors.cpu } } satisfies ChartConfig
  return (
    <ChartContainer config={config} className="aspect-auto h-48 w-full">
      <AreaChart data={data} margin={{ left: 0, right: 8 }}>
        <CartesianGrid vertical={false} />
        {timeAxis}
        <YAxis
          width={44}
          tickLine={false}
          axisLine={false}
          domain={[0, (dataMax: number) => Math.ceil(Math.max(dataMax, limit) * 1.1)]}
          tickFormatter={(v: number) => `${v}%`}
        />
        <ChartTooltip
          content={<ChartTooltipContent formatter={(v) => `${Number(v).toFixed(1)} % of a core`} />}
        />
        <ReferenceLine
          y={limit}
          stroke={colors.limit}
          strokeDasharray="4 4"
          label={{
            value: `limit ${limit}%`,
            position: "insideTopRight",
            fill: colors.limit,
            fontSize: 11,
          }}
        />
        <Area
          dataKey="cpu"
          type="monotone"
          stroke={colors.cpu}
          fill={colors.cpu}
          fillOpacity={0.25}
          {...live}
        />
      </AreaChart>
    </ChartContainer>
  )
}

export function MemoryChart({ data, limit }: { data: Point[]; limit: number | null }) {
  const config = {
    anon: { label: "Processes", color: colors.memory },
    file: { label: "Cache", color: colors.cache },
  } satisfies ChartConfig
  return (
    <ChartContainer config={config} className="aspect-auto h-48 w-full">
      <AreaChart data={data} margin={{ left: 0, right: 8 }}>
        <CartesianGrid vertical={false} />
        {timeAxis}
        <YAxis
          width={64}
          tickLine={false}
          axisLine={false}
          domain={[0, (dataMax: number) => Math.max(dataMax, limit ?? 0) * 1.1]}
          tickFormatter={(v: number) => formatBytes(v, 0)}
        />
        <ChartTooltip
          content={
            <ChartTooltipContent
              formatter={(v, name) =>
                `${config[name as "anon"]?.label ?? name}: ${formatBytes(Number(v))}`
              }
            />
          }
        />
        {limit != null && (
          <ReferenceLine
            y={limit}
            stroke={colors.limit}
            strokeDasharray="4 4"
            label={{
              value: `limit ${formatBytes(limit, 0)}`,
              position: "insideTopRight",
              fill: colors.limit,
              fontSize: 11,
            }}
          />
        )}
        <Area
          dataKey="anon"
          stackId="m"
          type="monotone"
          stroke={colors.memory}
          fill={colors.memory}
          fillOpacity={0.35}
          {...live}
        />
        <Area
          dataKey="file"
          stackId="m"
          type="monotone"
          stroke={colors.cache}
          fill={colors.cache}
          fillOpacity={0.25}
          {...live}
        />
      </AreaChart>
    </ChartContainer>
  )
}

export function NetworkChart({ data }: { data: Point[] }) {
  const config = {
    rx: { label: "Received", color: colors.rx },
    tx: { label: "Sent", color: colors.tx },
  } satisfies ChartConfig
  return (
    <ChartContainer config={config} className="aspect-auto h-48 w-full">
      <LineChart data={data} margin={{ left: 0, right: 8 }}>
        <CartesianGrid vertical={false} />
        {timeAxis}
        <YAxis
          width={72}
          tickLine={false}
          axisLine={false}
          domain={[0, (dataMax: number) => Math.max(dataMax * 1.1, 1024)]}
          tickFormatter={(v: number) => formatRate(v)}
        />
        <ChartTooltip
          content={
            <ChartTooltipContent
              formatter={(v, name) =>
                `${config[name as "rx"]?.label ?? name}: ${formatRate(Number(v))}`
              }
            />
          }
        />
        <Line dataKey="rx" type="monotone" stroke={colors.rx} strokeWidth={2} {...live} />
        <Line dataKey="tx" type="monotone" stroke={colors.tx} strokeWidth={2} {...live} />
      </LineChart>
    </ChartContainer>
  )
}

export function PidsChart({ data, limit }: { data: Point[]; limit: number | null }) {
  const config = { pids: { label: "Processes", color: colors.pids } } satisfies ChartConfig
  return (
    <ChartContainer config={config} className="aspect-auto h-48 w-full">
      <LineChart data={data} margin={{ left: 0, right: 8 }}>
        <CartesianGrid vertical={false} />
        {timeAxis}
        <YAxis
          width={44}
          tickLine={false}
          axisLine={false}
          allowDecimals={false}
          domain={[0, (dataMax: number) => Math.max(dataMax, limit ?? 0) + 2]}
        />
        <ChartTooltip content={<ChartTooltipContent />} />
        {limit != null && (
          <ReferenceLine
            y={limit}
            stroke={colors.limit}
            strokeDasharray="4 4"
            label={{
              value: `limit ${limit}`,
              position: "insideTopRight",
              fill: colors.limit,
              fontSize: 11,
            }}
          />
        )}
        <Line dataKey="pids" type="stepAfter" stroke={colors.pids} strokeWidth={2} {...live} />
      </LineChart>
    </ChartContainer>
  )
}

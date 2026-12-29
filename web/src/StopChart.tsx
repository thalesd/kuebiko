import { useCallback, useState, type KeyboardEvent, type PointerEvent } from 'react';
import type { TelemetryPoint } from './api';
import { formatFromStop } from './format';
import { Time } from './ui';

const WINDOW = 60;
const HEIGHT = 110;
const MARGIN = { top: 8, right: 14, bottom: 6, left: 40 };
/** Telemetry comes every second. A longer silence is a hole in the data, not a line. */
const GAP_SECONDS = 3;
const TICKS = [-60, -30, 0, 30, 60];

interface Sample extends TelemetryPoint {
  /** Seconds from the stop. */
  offset: number;
}

interface Series {
  title: string;
  value: (sample: Sample) => number;
  format: (value: number) => string;
  ticks: number[];
}

const minus = (text: string) => text.replace('-', '−');
// Adding zero turns -0 into 0.
const formatSpeed = (value: number) => `${minus((Math.round(value * 100) / 100 + 0).toFixed(2))} m/s`;
const formatBattery = (value: number) => `${value.toFixed(1)}%`;
const describe = (sample: Sample) =>
  `${formatFromStop(sample.offset)}: speed ${formatSpeed(sample.linearSpeed)}, battery ${formatBattery(sample.batteryPercent)}`;

export function StopChart({ stoppedAt, telemetry }: { stoppedAt: string; telemetry: TelemetryPoint[] }) {
  const [container, width] = useWidth();
  const [active, setActive] = useState<number | null>(null);

  const samples: Sample[] = telemetry.map((point) => ({
    ...point,
    offset: (Date.parse(point.at) - Date.parse(stoppedAt)) / 1000,
  }));
  const plotWidth = width - MARGIN.left - MARGIN.right;
  const x = (offset: number) => MARGIN.left + ((offset + WINDOW) / (2 * WINDOW)) * plotWidth;
  const nearest = (offset: number) =>
    samples.reduce(
      (best, sample, index) => (Math.abs(sample.offset - offset) < Math.abs(samples[best]!.offset - offset) ? index : best),
      0,
    );
  const selected = active === null ? undefined : samples[active];

  const onPointer = (event: PointerEvent<HTMLDivElement>) => {
    const left = event.clientX - event.currentTarget.getBoundingClientRect().left;
    setActive(nearest(((left - MARGIN.left) / plotWidth) * 2 * WINDOW - WINDOW));
  };
  const onKey = (event: KeyboardEvent) => {
    const current = active ?? nearest(0);
    const target = {
      ArrowLeft: current - 1,
      ArrowDown: current - 1,
      ArrowRight: current + 1,
      ArrowUp: current + 1,
      Home: 0,
      End: samples.length - 1,
    }[event.key];
    if (target === undefined) return;
    event.preventDefault();
    setActive(Math.min(samples.length - 1, Math.max(0, target)));
  };

  if (!samples.length) return <p className="empty">No telemetry was recorded around this stop.</p>;

  const speeds = samples.map((sample) => sample.linearSpeed);
  const series: Series[] = [
    { title: 'Speed (m/s)', value: (sample) => sample.linearSpeed, format: formatSpeed, ticks: speedTicks(speeds) },
    { title: 'Battery (%)', value: (sample) => sample.batteryPercent, format: formatBattery, ticks: [0, 50, 100] },
  ];
  const spoken = selected ?? samples[nearest(0)]!;
  return (
    <>
      <div
        ref={container}
        className="chart"
        role="slider"
        tabIndex={0}
        aria-label="Speed and battery by time from the stop"
        aria-valuemin={-WINDOW}
        aria-valuemax={WINDOW}
        aria-valuenow={Math.round(spoken.offset)}
        aria-valuetext={describe(spoken)}
        onPointerMove={onPointer}
        onPointerDown={onPointer}
        onPointerLeave={() => setActive(null)}
        onFocus={() => setActive((current) => current ?? nearest(0))}
        onBlur={() => setActive(null)}
        onKeyDown={onKey}
      >
        {series.map((item, index) => (
          <Plot key={item.title} series={item} samples={samples} selected={selected} width={width} x={x} named={index === 0} />
        ))}
        <svg width={width} height={22} aria-hidden="true">
          {TICKS.map((tick) => (
            <text key={tick} x={x(tick)} y={14} textAnchor={tick === -WINDOW ? 'start' : tick === WINDOW ? 'end' : 'middle'}>
              {tick === 0 ? 'Stop' : `${tick > 0 ? '+' : '−'}${Math.abs(tick)} s`}
            </text>
          ))}
        </svg>
        {selected && (
          <div className={selected.offset > 0 ? 'tooltip flipped' : 'tooltip'} style={{ left: x(selected.offset) }} aria-hidden="true">
            <strong>{formatSpeed(selected.linearSpeed)}</strong> speed
            <br />
            <strong>{formatBattery(selected.batteryPercent)}</strong> battery
            <br />
            <Time at={selected.at} short />, {formatFromStop(selected.offset)}
          </div>
        )}
      </div>
      <details>
        <summary>Show as a table</summary>
        <div className="table-scroll" tabIndex={0} role="region" aria-label="Telemetry around the stop">
          <table>
            <thead>
              <tr>
                <th scope="col">Time</th>
                <th scope="col">From the stop</th>
                <th scope="col">Speed</th>
                <th scope="col">Battery</th>
              </tr>
            </thead>
            <tbody>
              {samples.map((sample, index) => (
                <tr key={index}>
                  <td>
                    <Time at={sample.at} short />
                  </td>
                  <td>{formatFromStop(sample.offset)}</td>
                  <td>{formatSpeed(sample.linearSpeed)}</td>
                  <td>{formatBattery(sample.batteryPercent)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </>
  );
}

interface PlotProps {
  series: Series;
  samples: Sample[];
  selected?: Sample;
  width: number;
  x: (offset: number) => number;
  /** Whether to write what the line of the stop is. */
  named: boolean;
}

function Plot({ series, samples, selected, width, x, named }: PlotProps) {
  const [low, high] = [series.ticks[0]!, series.ticks.at(-1)!];
  const bottom = HEIGHT - MARGIN.bottom;
  const y = (value: number) => bottom - ((value - low) / (high - low)) * (bottom - MARGIN.top);
  const path = samples
    .map((sample, index) => {
      const previous = samples[index - 1];
      const joined = previous && sample.offset - previous.offset <= GAP_SECONDS;
      return `${joined ? 'L' : 'M'}${x(sample.offset).toFixed(1)} ${y(series.value(sample)).toFixed(1)}`;
    })
    .join('');
  return (
    <>
      <p className="plot-title">{series.title}</p>
      <svg width={width} height={HEIGHT} aria-hidden="true">
        {series.ticks.map((tick) => (
          <g key={tick}>
            <line className="grid" x1={MARGIN.left} x2={width - MARGIN.right} y1={y(tick)} y2={y(tick)} />
            <text x={MARGIN.left - 8} y={y(tick)} dy="0.35em" textAnchor="end">
              {minus(String(tick))}
            </text>
          </g>
        ))}
        <line className="stop-line" x1={x(0)} x2={x(0)} y1={0} y2={HEIGHT} />
        {named && (
          <text className="stop-name" x={x(0) + 6} y={MARGIN.top + 12}>
            Robot stopped
          </text>
        )}
        <path className="line" d={path} />
        {selected && (
          <>
            <line className="crosshair" x1={x(selected.offset)} x2={x(selected.offset)} y1={0} y2={HEIGHT} />
            <circle cx={x(selected.offset)} cy={y(series.value(selected))} r={5} />
          </>
        )}
      </svg>
    </>
  );
}

/** Zero is always there, and so is a negative side only when the robot moved backwards. */
function speedTicks(speeds: number[]) {
  const limit = (value: number) => [0.1, 0.2, 0.3, 0.5, 1, 2, 5].find((step) => step >= value) ?? Math.ceil(value);
  const [slowest, fastest] = [Math.min(...speeds), Math.max(...speeds)];
  return slowest < -0.01 ? [-limit(-slowest), 0, limit(fastest)] : [0, limit(fastest)];
}

function useWidth() {
  const [width, setWidth] = useState(640);
  const ref = useCallback((element: HTMLElement | null) => {
    if (!element) return;
    const observer = new ResizeObserver(([entry]) => setWidth(entry!.contentRect.width));
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  return [ref, width] as const;
}

import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { alertMonth } from './hr-alert-action';
import { HrMetricUnit, axisTicks, formatMetric } from './hr-metrics-common';

export interface HrMetricChartPoint { month: string; value: number | null; suppressed: boolean }

const W = 860, H = 230, LEFT = 62, RIGHT = 20, TOP = 16, BOTTOM = 28;

/**
 * Динаміка одного показника за місяцями: одна лінія від нуля. Прихований або відсутній місяць — розрив лінії, а не нуль; точне число — у підказці
 * (миша чи клавіатура) і в таблиці під графіком.
 */
@Component({
  selector: 'app-hr-metric-chart',
  imports: [TranslocoPipe],
  template: `
    <div class="wrap">
      <svg [attr.viewBox]="'0 0 ' + w + ' ' + h" role="group" [attr.aria-label]="label()" data-test="chart" (pointerleave)="active.set(null)">
        @for (t of ticks(); track t) {
          <line class="grid" [class.zero]="t === 0" [attr.x1]="left" [attr.x2]="w - right" [attr.y1]="y(t)" [attr.y2]="y(t)" />
          <text class="tick" text-anchor="end" [attr.x]="left - 8" [attr.y]="y(t) + 4">{{ fmt(t) }}</text>
        }
        @for (p of points(); track p.month; let i = $index) {
          @if (i % step() === 0) { <text class="tick" text-anchor="middle" [attr.x]="x(i)" [attr.y]="h - 8">{{ month(p.month) }}</text> }
        }
        @if (threshold(); as t) {
          <line class="threshold" [attr.x1]="left" [attr.x2]="w - right" [attr.y1]="y(t)" [attr.y2]="y(t)" data-test="chart-threshold" />
          <text class="tick" text-anchor="end" [attr.x]="w - right" [attr.y]="y(t) + 14">{{ 'reports.hrMetrics.threshold' | transloco: { value: fmt(t) } }}</text>
        }
        @for (s of segments(); track $index) { <path class="line" [attr.d]="s" /> }
        @for (p of points(); track p.month; let i = $index) {
          @if (p.value !== null) { <circle class="dot" [class.on]="active() === i" r="4" [attr.cx]="x(i)" [attr.cy]="y(p.value)" /> }
          <rect class="hit" tabindex="0" role="img" [attr.aria-label]="tip(p)" [attr.x]="x(i) - band() / 2" [attr.y]="top" [attr.width]="band()" [attr.height]="h - top - bottom"
                (pointerenter)="active.set(i)" (focus)="active.set(i)" (blur)="active.set(null)" [attr.data-test]="'point-' + p.month" />
        }
        @if (last(); as l) { <text class="end" [attr.text-anchor]="l.i > 0 ? 'end' : 'start'" [attr.x]="x(l.i) + (l.i > 0 ? 4 : 0)" [attr.y]="y(l.value) - 10">{{ fmt(l.value) }}</text> }
      </svg>
      @if (tipView(); as t) { <div class="tip" [style.left.%]="t.left" [style.top.%]="t.top" [class.flip]="t.flip" data-test="chart-tip">{{ t.text }}</div> }
    </div>
  `,
  styles: `
    .wrap { position: relative; } svg { display: block; width: 100%; height: auto; overflow: visible; }
    .grid { stroke: var(--ui-line); stroke-width: 1; } .grid.zero { stroke: var(--ui-line-2); }
    .tick { fill: var(--ui-mute); font: 11px var(--ui-sans); font-variant-numeric: tabular-nums; }
    .threshold { stroke: var(--ui-ink-2); stroke-width: 1.5; stroke-dasharray: 6 4; }
    .line { fill: none; stroke: var(--ui-acc); stroke-width: 2; stroke-linejoin: round; stroke-linecap: round; }
    .dot { fill: var(--ui-acc); stroke: var(--ui-bg); stroke-width: 2; } .dot.on { r: 6px; }
    .hit { fill: transparent; outline: none; } .hit:focus-visible { stroke: var(--ui-acc); stroke-width: 1; }
    .end { fill: var(--ui-ink); font: 600 12px var(--ui-sans); }
    .tip { position: absolute; transform: translate(12px, -100%); pointer-events: none; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r); box-shadow: var(--ui-shadow-pop);
      padding: 6px 10px; font-size: 12px; white-space: nowrap; }
    .tip.flip { transform: translate(calc(-100% - 12px), -100%); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrMetricChart {
  readonly points = input.required<HrMetricChartPoint[]>();
  readonly unit = input.required<HrMetricUnit>();
  readonly label = input.required<string>();
  readonly hiddenLabel = input.required<string>();
  readonly noDataLabel = input.required<string>();
  readonly threshold = input<number | null>(null);

  protected readonly w = W;
  protected readonly h = H;
  protected readonly left = LEFT;
  protected readonly right = RIGHT;
  protected readonly top = TOP;
  protected readonly bottom = BOTTOM;
  protected readonly month = alertMonth;
  protected readonly active = signal<number | null>(null);

  protected readonly ticks = computed(() => {
    const v = [...this.points().flatMap((p) => (p.value === null ? [] : [p.value])), ...(this.threshold() === null ? [] : [this.threshold()!])];
    return axisTicks(Math.min(0, ...v), Math.max(0, ...v));
  });
  protected readonly band = computed(() => (W - LEFT - RIGHT) / Math.max(1, this.points().length));
  protected readonly step = computed(() => Math.max(1, Math.ceil(this.points().length / 12)));
  /** Відрізки без пропусків: місяць без числа розриває лінію. */
  protected readonly segments = computed(() => {
    const out: string[] = [];
    let current = '';
    this.points().forEach((p, i) => {
      if (p.value === null) { if (current) out.push(current); current = ''; }
      else current += `${current ? 'L' : 'M'}${this.x(i)} ${this.y(p.value)}`;
    });
    if (current) out.push(current);
    return out;
  });
  protected readonly last = computed(() => {
    const p = this.points();
    for (let i = p.length - 1; i >= 0; i--) { const value = p[i].value; if (value !== null) return { i, value }; }
    return null;
  });
  protected readonly tipView = computed(() => {
    const i = this.active();
    const p = i === null ? undefined : this.points()[i];
    if (i === null || !p) return null;
    return { text: this.tip(p), left: (this.x(i) / W) * 100, top: ((p.value === null ? H / 2 : this.y(p.value)) / H) * 100, flip: i > this.points().length / 2 };
  });

  protected x(i: number): number { return LEFT + this.band() * (i + 0.5); }
  protected y(v: number): number {
    const t = this.ticks();
    const lo = t[0], hi = t[t.length - 1];
    return TOP + ((hi - v) / (hi - lo || 1)) * (H - TOP - BOTTOM);
  }
  protected fmt(v: number): string { return formatMetric(v, this.unit()); }
  protected tip(p: HrMetricChartPoint): string {
    return `${alertMonth(p.month)}: ${p.suppressed ? this.hiddenLabel() : p.value === null ? this.noDataLabel() : this.fmt(p.value)}`;
  }
}

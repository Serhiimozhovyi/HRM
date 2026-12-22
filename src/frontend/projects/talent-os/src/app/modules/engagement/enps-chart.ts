import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { EnpsPointDto } from 'api';
import { kyivDate } from '../../core/format/format.pipes';
import { signed } from '../manager/manager-common';

const W = 720, H = 220, LEFT = 48, RIGHT = 24, TOP = 22, BOTTOM = 28;

/** Динаміка eNPS: одна лінія на сталій шкалі від −100 до 100. Приховане опитування розриває лінію. Ті самі числа — в таблиці поруч і в підказці. */
@Component({
  selector: 'app-enps-chart',
  imports: [TranslocoPipe],
  template: `
    <div class="wrap">
      <svg [attr.viewBox]="'0 0 ' + w + ' ' + h" role="group" [attr.aria-label]="'engagement.enps.chart' | transloco" data-test="enps-chart" (pointerleave)="active.set(null)">
        @for (t of ticks; track t) {
          <line class="grid" [class.zero]="t === 0" [attr.x1]="left" [attr.x2]="w - right" [attr.y1]="y(t)" [attr.y2]="y(t)" />
          <text class="tick" text-anchor="end" [attr.x]="left - 8" [attr.y]="y(t) + 4">{{ num(t) }}</text>
        }
        @for (s of segments(); track $index) { <path class="line" [attr.d]="s" /> }
        @for (p of items(); track p.id; let i = $index) {
          <text class="tick" text-anchor="middle" [attr.x]="x(i)" [attr.y]="h - 8">{{ p.date.slice(3) }}</text>
          @if (p.score !== null) { <circle class="dot" [class.on]="active() === i" r="4" [attr.cx]="x(i)" [attr.cy]="y(p.score)" /> }
          <rect class="hit" tabindex="0" role="img" [attr.x]="x(i) - band() / 2" [attr.y]="top" [attr.width]="band()" [attr.height]="h - top - bottom"
                [attr.aria-label]="p.date + ': ' + (p.score === null ? ('engagement.hidden' | transloco) : num(p.score))" (pointerenter)="active.set(i)" (focus)="active.set(i)" (blur)="active.set(null)" />
        }
        @if (last(); as l) { <text class="end" text-anchor="middle" [attr.x]="x(l.i)" [attr.y]="y(l.score) - 12">{{ num(l.score) }}</text> }
      </svg>
      @if (tip(); as t) {
        <div class="tip" [style.left.%]="t.left" [style.top.%]="t.top" [class.flip]="t.flip" data-test="enps-tip"><b>{{ t.p.score === null ? ('engagement.hidden' | transloco) : num(t.p.score) }}</b> {{ t.p.title }}</div>
      }
    </div>
  `,
  styles: `
    .wrap { position: relative; } svg { display: block; width: 100%; height: auto; overflow: visible; }
    .grid { stroke: var(--ui-line); stroke-width: 1; } .grid.zero { stroke: var(--ui-line-2); }
    .tick { fill: var(--ui-mute); font: 11px var(--ui-sans); font-variant-numeric: tabular-nums; }
    .line { fill: none; stroke: var(--ui-acc); stroke-width: 2; stroke-linejoin: round; stroke-linecap: round; }
    .dot { fill: var(--ui-acc); stroke: var(--ui-bg); stroke-width: 2; } .dot.on { r: 6px; }
    .hit { fill: transparent; outline: none; } .hit:focus-visible { stroke: var(--ui-acc); stroke-width: 1; }
    .end { fill: var(--ui-ink); font: 600 13px var(--ui-sans); }
    .tip { position: absolute; transform: translate(12px, -100%); pointer-events: none; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r); box-shadow: var(--ui-shadow-pop);
      padding: 6px 10px; font-size: 12px; white-space: nowrap; }
    .tip.flip { transform: translate(calc(-100% - 12px), -100%); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EnpsChart {
  /** Від найновішого до найдавнішого, як віддає сервер. */
  readonly history = input.required<readonly EnpsPointDto[]>();
  protected readonly w = W;
  protected readonly h = H;
  protected readonly left = LEFT;
  protected readonly right = RIGHT;
  protected readonly top = TOP;
  protected readonly bottom = BOTTOM;
  protected readonly ticks = [-100, -50, 0, 50, 100];
  protected readonly num = signed;
  protected readonly active = signal<number | null>(null);
  protected readonly items = computed(() => [...this.history()].reverse()
    .map((p) => ({ id: p.surveyId, title: p.title, date: kyivDate(p.closedAt), score: p.figures.score === null ? null : Number(p.figures.score) })));
  protected readonly band = computed(() => (W - LEFT - RIGHT) / Math.max(1, this.items().length));
  protected readonly segments = computed(() => {
    const out: string[] = [];
    let current = '';
    this.items().forEach((p, i) => {
      if (p.score === null) { if (current) out.push(current); current = ''; }
      else current += `${current ? 'L' : 'M'}${this.x(i)} ${this.y(p.score)}`;
    });
    return current ? [...out, current] : out;
  });
  protected readonly last = computed(() => {
    const p = this.items();
    for (let i = p.length - 1; i >= 0; i--) { const score = p[i].score; if (score !== null) return { i, score }; }
    return null;
  });
  protected readonly tip = computed(() => {
    const i = this.active();
    const p = i === null ? undefined : this.items()[i];
    return i === null || !p ? null : { p, left: (this.x(i) / W) * 100, top: (this.y(p.score ?? 0) / H) * 100, flip: i >= this.items().length / 2 };
  });

  protected x(i: number): number { return LEFT + this.band() * (i + 0.5); }
  protected y(v: number): number { return TOP + ((100 - v) / 200) * (H - TOP - BOTTOM); }
}

import { A11yModule } from '@angular/cdk/a11y';
import { CdkConnectedOverlay, CdkOverlayOrigin, type ConnectedPosition } from '@angular/cdk/overlay';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, effect, forwardRef, inject, input, output, signal, untracked, viewChild } from '@angular/core';
import { NG_VALIDATORS, NG_VALUE_ACCESSOR, type ControlValueAccessor, type ValidationErrors, type Validator } from '@angular/forms';
import { UiIcon } from '../icon/icon';
import { addDays, addMonths, formatDate, monthGrid, parseDate, todayIso, weekday } from './date-math';

const MONTHS = ['Січень', 'Лютий', 'Березень', 'Квітень', 'Травень', 'Червень', 'Липень', 'Серпень', 'Вересень', 'Жовтень', 'Листопад', 'Грудень'];
const WEEKDAYS = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд'];
const dayLabelFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: 'UTC', weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });

let nextId = 0;

/**
 * Поле дати `ДД.ММ.РРРР` з календарем. Замінює `<input type="date">`, який показує формат мови браузера.
 * Значення — ISO `YYYY-MM-DD` або `''`. Працює з `formControlName` чи з `[value]` + `(valueChange)`.
 * Неповна чи неіснуюча дата лишається в полі з помилкою, а значення тоді `''` (у формах — ще й помилка `uiDate`).
 */
@Component({
  selector: 'ui-date-input',
  imports: [A11yModule, CdkConnectedOverlay, CdkOverlayOrigin, UiIcon],
  template: `
    <div class="box" cdkOverlayOrigin #origin="cdkOverlayOrigin">
      <input #field type="text" size="10" inputmode="numeric" autocomplete="off" maxlength="10" placeholder="дд.мм.рррр"
             [id]="inputId()" [value]="text()" [disabled]="isDisabled()"
             [attr.aria-invalid]="invalid() || showError() ? 'true' : null"
             [attr.aria-describedby]="showError() ? errorId : describedBy()"
             (input)="typed($event)" (blur)="blurred()" (keydown.alt.arrowdown)="$event.preventDefault(); show()" />
      <button type="button" class="cal" [disabled]="isDisabled()" aria-label="Відкрити календар" aria-haspopup="dialog"
              [attr.aria-expanded]="open()" (click)="open() ? close() : show()"><ui-icon name="calendar" [size]="15" /></button>
    </div>
    @if (showError()) { <span class="err" role="alert" [id]="errorId">Введіть наявну дату як дд.мм.рррр</span> }

    <ng-template cdkConnectedOverlay [cdkConnectedOverlayOrigin]="origin" [cdkConnectedOverlayOpen]="open()"
                 [cdkConnectedOverlayPositions]="positions" (overlayOutsideClick)="outside($event)" (detach)="open.set(false)">
      <div class="pop" #pop role="dialog" aria-modal="true" aria-label="Вибір дати" cdkTrapFocus tabindex="-1" (keydown)="key($event)">
        <div class="head">
          <button type="button" class="nav" aria-label="Попередній місяць" (click)="shift(-1)"><ui-icon name="chevron-left" /></button>
          <select aria-label="Місяць" (change)="pickMonth($event)">
            @for (m of months; track m) { <option [value]="$index" [selected]="$index === month()">{{ m }}</option> }
          </select>
          <select aria-label="Рік" (change)="pickYear($event)">
            @for (y of years(); track y) { <option [value]="y" [selected]="y === year()">{{ y }}</option> }
          </select>
          <button type="button" class="nav" aria-label="Наступний місяць" (click)="shift(1)"><ui-icon name="chevron-right" /></button>
        </div>
        <table role="grid">
          <thead><tr>@for (w of weekdays; track w) { <th scope="col">{{ w }}</th> }</tr></thead>
          <tbody>
            @for (week of grid(); track week[0]) {
              <tr>
                @for (d of week; track d) {
                  <td role="gridcell" [attr.aria-selected]="d === iso()">
                    <button type="button" class="day" [class.other]="d.slice(0, 7) !== active().slice(0, 7)" [class.today]="d === today()"
                            [class.sel]="d === iso()" [attr.aria-current]="d === today() ? 'date' : null" [attr.aria-label]="dayLabel(d)"
                            [attr.aria-disabled]="blocked(d) ? 'true' : null" [attr.tabindex]="d === active() ? 0 : -1" [attr.data-day]="d"
                            (click)="pick(d)">{{ +d.slice(8) }}</button>
                  </td>
                }
              </tr>
            }
          </tbody>
        </table>
      </div>
    </ng-template>
  `,
  styleUrl: './date-input.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  providers: [
    { provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => UiDateInput), multi: true },
    { provide: NG_VALIDATORS, useExisting: forwardRef(() => UiDateInput), multi: true },
  ],
})
export class UiDateInput implements ControlValueAccessor, Validator {
  /** id внутрішнього поля для підпису: `[inputId]="f.controlId"`. */
  readonly inputId = input('');
  readonly value = input<string | null | undefined>(undefined);
  readonly min = input<string | null>(null);
  readonly max = input<string | null>(null);
  readonly disabled = input(false);
  readonly invalid = input(false);
  readonly describedBy = input<string | null>(null);
  readonly valueChange = output<string>();

  protected readonly months = MONTHS;
  protected readonly weekdays = WEEKDAYS;
  protected readonly errorId = `ui-date-error-${nextId++}`;
  protected readonly positions: ConnectedPosition[] = [
    { originX: 'start', originY: 'bottom', overlayX: 'start', overlayY: 'top', offsetY: 4 },
    { originX: 'start', originY: 'top', overlayX: 'start', overlayY: 'bottom', offsetY: -4 },
    { originX: 'end', originY: 'bottom', overlayX: 'end', overlayY: 'top', offsetY: 4 },
    { originX: 'end', originY: 'top', overlayX: 'end', overlayY: 'bottom', offsetY: -4 },
  ];

  protected readonly iso = signal('');
  protected readonly text = signal('');
  protected readonly open = signal(false);
  protected readonly active = signal(todayIso());
  protected readonly today = signal(todayIso());
  private readonly formDisabled = signal(false);
  private readonly left = signal(false);

  protected readonly isDisabled = computed(() => this.disabled() || this.formDisabled());
  private readonly bad = computed(() => this.text().trim() !== '' && !this.iso());
  protected readonly showError = computed(() => this.bad() && this.left());
  protected readonly grid = computed(() => monthGrid(this.active()));
  protected readonly month = computed(() => Number(this.active().slice(5, 7)) - 1);
  protected readonly year = computed(() => Number(this.active().slice(0, 4)));
  protected readonly years = computed(() => {
    const now = Number(this.today().slice(0, 4));
    const from = Math.min(this.year(), Number(this.min()?.slice(0, 4) ?? now - 90));
    const to = Math.max(this.year(), Number(this.max()?.slice(0, 4) ?? now + 10));
    return Array.from({ length: to - from + 1 }, (_, i) => from + i);
  });

  private readonly field = viewChild.required<ElementRef<HTMLInputElement>>('field');
  private readonly pop = viewChild<ElementRef<HTMLElement>>('pop');
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly injector = inject(Injector);
  private onChange: (v: string) => void = () => undefined;
  private onTouched: () => void = () => undefined;
  private onValidator: () => void = () => undefined;

  constructor() {
    effect(() => {
      const v = this.value();
      // Поки людина набирає, батьківське значення (наприклад типова дата замість '') не затирає недописане; див. blurred().
      if (v !== undefined) untracked(() => { if (!this.bad() || document.activeElement !== this.field().nativeElement) this.sync(v); });
    });
  }

  writeValue(v: string | null): void { this.sync(v); }
  registerOnChange(fn: (v: string) => void): void { this.onChange = fn; }
  registerOnTouched(fn: () => void): void { this.onTouched = fn; }
  registerOnValidatorChange(fn: () => void): void { this.onValidator = fn; }
  setDisabledState(disabled: boolean): void { this.formDisabled.set(disabled); }
  validate(): ValidationErrors | null { return this.bad() ? { uiDate: true } : null; }

  protected typed(e: Event): void {
    const el = e.target as HTMLInputElement;
    // Крапки після дня й місяця ставимо самі, коли дописують у кінець; введена вручну друга крапка зайва.
    if ((e as InputEvent).inputType === 'insertText' && el.selectionStart === el.value.length) {
      let t = el.value.replace(/\.{2,}/g, '.');
      if (/^\d{2}(\.\d{2})?$/.test(t)) t += '.';
      if (t !== el.value) el.value = t;
    }
    const iso = parseDate(el.value) ?? '';
    if (iso && el.value.trim().startsWith(iso)) el.value = formatDate(iso); // вставлено ISO
    this.left.set(false);
    this.set(el.value, iso);
  }

  protected blurred(): void {
    this.left.set(true);
    if (this.bad() && this.value()) this.sync(this.value()!); // екран лишив свою дату — показуємо її, а не недописане
    if (this.iso()) this.text.set(formatDate(this.iso()));
    // Сигнал міг не змінитися (`1.2.2026` уже показано як є), тож синхронізуємо поле напряму.
    this.field().nativeElement.value = this.text();
    this.onTouched();
  }

  protected show(): void {
    if (this.isDisabled()) return;
    this.today.set(todayIso());
    this.active.set(this.clamp(this.iso() || this.today()));
    this.open.set(true);
    this.focusActive();
  }

  protected close(): void {
    this.open.set(false);
    this.field().nativeElement.focus();
  }

  protected outside(e: MouseEvent): void {
    if (!this.host.contains(e.target as Node)) this.open.set(false);
  }

  protected pick(d: string): void {
    if (this.blocked(d)) return;
    this.set(formatDate(d), d);
    this.close();
  }

  protected blocked(d: string): boolean {
    const [min, max] = [this.min(), this.max()];
    return (!!min && d < min) || (!!max && d > max);
  }

  protected dayLabel(d: string): string { return dayLabelFmt.format(new Date(`${d}T00:00:00Z`)); }
  protected shift(months: number): void { this.active.set(this.clamp(addMonths(this.active(), months))); }
  protected pickMonth(e: Event): void { this.shift(Number((e.target as HTMLSelectElement).value) - this.month()); }
  protected pickYear(e: Event): void { this.shift((Number((e.target as HTMLSelectElement).value) - this.year()) * 12); }

  protected key(e: KeyboardEvent): void {
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); this.close(); return; }
    if (!(e.target as HTMLElement).classList.contains('day')) return;
    const a = this.active();
    const step = e.shiftKey ? 12 : 1;
    const moves: Record<string, () => string> = {
      ArrowLeft: () => addDays(a, -1), ArrowRight: () => addDays(a, 1), ArrowUp: () => addDays(a, -7), ArrowDown: () => addDays(a, 7),
      Home: () => addDays(a, -weekday(a)), End: () => addDays(a, 6 - weekday(a)),
      PageUp: () => addMonths(a, -step), PageDown: () => addMonths(a, step),
    };
    const next = moves[e.key]?.();
    if (!next) return;
    e.preventDefault();
    this.active.set(this.clamp(next));
    this.focusActive();
  }

  private clamp(d: string): string {
    const [min, max] = [this.min(), this.max()];
    return min && d < min ? min : max && d > max ? max : d;
  }

  private sync(v: string | null): void {
    const iso = v ? parseDate(v.slice(0, 10)) ?? '' : '';
    if (iso && iso === this.iso()) return;
    this.iso.set(iso);
    this.text.set(formatDate(iso));
    this.left.set(false);
  }

  private set(text: string, iso: string): void {
    const [prev, wasBad] = [this.iso(), this.bad()];
    this.text.set(text);
    this.iso.set(iso);
    if (iso !== prev) {
      this.onChange(iso);
      this.valueChange.emit(iso);
    } else if (wasBad !== this.bad()) {
      this.onValidator();
    }
  }

  private focusActive(): void {
    afterNextRender(() => this.pop()?.nativeElement.querySelector<HTMLElement>(`[data-day="${this.active()}"]`)?.focus(), { injector: this.injector });
  }
}

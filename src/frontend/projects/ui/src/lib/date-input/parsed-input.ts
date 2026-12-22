import { Directive, ElementRef, computed, effect, input, output, signal, untracked, viewChild } from '@angular/core';
import type { ControlValueAccessor, ValidationErrors, Validator } from '@angular/forms';

let nextId = 0;

/**
 * Основа текстових полів з розбором (`ui-date-input`, `ui-time-input`): на екрані — український формат, у коді — ISO або `''`.
 * Працює з `formControlName` чи з `[value]` + `(valueChange)`. Неповне чи неіснуюче значення лишається в полі з помилкою,
 * а назовні тоді йде `''` (у формах — ще й помилка `uiParse`).
 */
@Directive()
export abstract class UiParsedInput implements ControlValueAccessor, Validator {
  /** id внутрішнього поля для підпису: `[inputId]="f.controlId"`. */
  readonly inputId = input('');
  readonly value = input<string | null | undefined>(undefined);
  readonly disabled = input(false);
  readonly invalid = input(false);
  readonly describedBy = input<string | null>(null);
  readonly valueChange = output<string>();

  protected readonly errorId = `ui-parsed-error-${nextId++}`;
  protected readonly iso = signal('');
  protected readonly text = signal('');
  private readonly formDisabled = signal(false);
  private readonly left = signal(false);
  protected readonly isDisabled = computed(() => this.disabled() || this.formDisabled());
  private readonly bad = computed(() => this.text().trim() !== '' && !this.iso());
  protected readonly showError = computed(() => this.bad() && this.left());
  protected readonly field = viewChild.required<ElementRef<HTMLInputElement>>('field');

  private onChange: (v: string) => void = () => undefined;
  private onTouched: () => void = () => undefined;
  private onValidator: () => void = () => undefined;

  /** Введений текст → значення; null — неповний чи неіснуючий. */
  protected abstract parse(text: string): string | null;
  protected abstract format(value: string): string;
  /** Роздільники, які ставимо самі, коли дописують у кінець. */
  protected abstract mask(text: string): string;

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
  validate(): ValidationErrors | null { return this.bad() ? { uiParse: true } : null; }

  protected typed(e: Event): void {
    const el = e.target as HTMLInputElement;
    if ((e as InputEvent).inputType === 'insertText' && el.selectionStart === el.value.length) {
      const masked = this.mask(el.value);
      if (masked !== el.value) el.value = masked;
    }
    const iso = this.parse(el.value) ?? '';
    if (iso && el.value.trim() === iso) el.value = this.format(iso); // вставлено ISO
    this.left.set(false);
    this.set(el.value, iso);
  }

  protected blurred(): void {
    this.left.set(true);
    if (this.bad() && this.value()) this.sync(this.value()!); // екран лишив своє значення — показуємо його, а не недописане
    if (this.iso()) this.text.set(this.format(this.iso()));
    // Сигнал міг не змінитися, тож синхронізуємо поле напряму.
    this.field().nativeElement.value = this.text();
    this.onTouched();
  }

  protected set(text: string, iso: string): void {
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

  private sync(v: string | null): void {
    const iso = v ? this.parse(v) ?? '' : '';
    if (iso && iso === this.iso()) return;
    this.iso.set(iso);
    this.text.set(iso ? this.format(iso) : '');
    this.left.set(false);
  }
}

import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { AbstractControl, FormControl, FormGroup, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranPostDto, VeteransService } from 'api';
import { UiButton, UiDrawer, UiFormField, UiToastService } from 'ui';
import { quiet } from '../hr-control/control-common';
import { VETERAN_CHANNELS } from './veteran-actions';
import { AUDIENCES, Attempt, DESK_STYLES, POST_CATEGORIES, deskError, isStale } from './veterans-desk';

/** Текст матеріалу — простий: посилання лише в окремому полі джерела (як `MonitoringRules.IsPlainText`). */
const plain = (c: AbstractControl): ValidationErrors | null => (/https?:\/\/|www\.|<\/?[a-z]|\]\(/i.test(String(c.value)) ? { plain: true } : null);
const filled = (c: AbstractControl): ValidationErrors | null => (String(c.value).trim() ? null : { required: true });
const https = (c: AbstractControl): ValidationErrors | null => {
  try { return new URL(String(c.value).trim()).protocol === 'https:' ? null : { url: true }; } catch { return { url: true }; }
};
const area = (max: number, required = true) => new FormControl('', { nonNullable: true, validators: [Validators.maxLength(max), plain, ...(required ? [filled] : [])] });

/** Поля за вимогою БВ-5: ключ, межа довжини, рядків у полі. */
const FIELDS = [
  { key: 'whatHappened', max: 600, rows: 4 }, { key: 'forWhom', max: 200, rows: 2 }, { key: 'whatYouGet', max: 400, rows: 3 },
  { key: 'whatToDo', max: 400, rows: 3 }, { key: 'deadlines', max: 200, rows: 2 },
] as const;

/** Новий матеріал або правка чернетки. Збереження нічого не публікує: далі потрібне погодження. */
@Component({
  selector: 'app-veteran-post-form',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="(post() ? 'veteransDesk.postForm.editTitle' : 'veteransDesk.postForm.newTitle') | transloco" [subtitle]="'veteransDesk.postForm.subtitle' | transloco" (closed)="closed.emit()">
      <form class="form" [formGroup]="form" (ngSubmit)="save()" id="veteran-post-form" novalidate>
        <ui-form-field #tt [label]="'veteransDesk.postForm.title' | transloco" [required]="true" [error]="problem('title')">
          <input [id]="tt.controlId" type="text" maxlength="120" formControlName="title" data-test="post-title" />
        </ui-form-field>
        @for (f of fields; track f.key) {
          <ui-form-field #x [label]="'veteransDesk.postForm.' + f.key | transloco" [required]="f.key !== 'deadlines'" [error]="problem(f.key)">
            <textarea [id]="x.controlId" [rows]="f.rows" [attr.maxlength]="f.max" [formControlName]="f.key" [attr.data-test]="'post-' + f.key"></textarea>
          </ui-form-field>
        }
        <ui-form-field #su [label]="'veteransDesk.postForm.sourceUrl' | transloco" [required]="true" [hint]="'veteransDesk.postForm.sourceHint' | transloco" [error]="problem('sourceUrl')">
          <input [id]="su.controlId" type="url" maxlength="2000" formControlName="sourceUrl" data-test="post-sourceUrl" />
        </ui-form-field>
        <ui-form-field #au [label]="'veterans.work.audience' | transloco" [required]="true" [error]="problem('audience')">
          <select [id]="au.controlId" formControlName="audience" data-test="post-audience">
            <option value="" disabled>{{ 'veteransDesk.choose' | transloco }}</option>
            @for (a of audiences; track a) { <option [value]="a">{{ 'veterans.work.audiences.' + a | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #ca [label]="'veteransDesk.posts.category' | transloco" [required]="true" [error]="problem('category')">
          <select [id]="ca.controlId" formControlName="category" data-test="post-category">
            <option value="" disabled>{{ 'veteransDesk.choose' | transloco }}</option>
            @for (c of categories; track c) { <option [value]="c">{{ 'veteransDesk.postCategories.' + c | transloco }}</option> }
          </select>
        </ui-form-field>
        <fieldset>
          <legend>{{ 'veteransDesk.postForm.channels' | transloco }}</legend>
          @for (c of channelList; track c) {
            <label class="check"><input type="checkbox" [checked]="channels().includes(c)" (change)="toggle(c)" />{{ 'veterans.work.channel.' + c | transloco }}</label>
          }
        </fieldset>
        @if (error()) { <p class="err" role="alert" data-test="post-error">{{ error() }}</p> }
      </form>
      <button uiDrawerActions uiButton variant="primary" type="submit" form="veteran-post-form" [disabled]="saving()" data-test="post-save">{{ 'veteransDesk.postForm.save' | transloco }}</button>
      <button uiDrawerActions uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
    </ui-drawer>
  `,
  styles: `${DESK_STYLES} fieldset { border: 0; padding: 0; margin: 0; display: flex; gap: 16px; } legend { font-weight: 600; padding: 0 0 6px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranPostForm implements OnInit {
  /** Чернетка, яку змінюють; порожньо — новий матеріал. */
  readonly post = input<VeteranPostDto | null>(null);
  readonly closed = output<void>();
  readonly saved = output<VeteranPostDto>();
  /** Чернетку змінив хтось інший: перечитати, введене лишається. */
  readonly stale = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly attempt = new Attempt();
  protected readonly fields = FIELDS;
  protected readonly audiences = AUDIENCES;
  protected readonly categories = POST_CATEGORIES;
  protected readonly channelList = VETERAN_CHANNELS;
  protected readonly channels = signal<readonly string[]>([]);
  protected readonly submitted = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly form = new FormGroup({
    title: area(120), whatHappened: area(600), forWhom: area(200), whatYouGet: area(400), whatToDo: area(400), deadlines: area(200, false),
    sourceUrl: new FormControl('', { nonNullable: true, validators: [https] }),
    audience: new FormControl('', { nonNullable: true, validators: [Validators.required] }), category: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
  });
  private base = this.form.getRawValue();
  private baseChannels = '';

  ngOnInit(): void {
    const p = this.post();
    if (!p) return;
    this.base = {
      title: p.title, whatHappened: p.whatHappened, forWhom: p.forWhom, whatYouGet: p.whatYouGet, whatToDo: p.whatToDo, deadlines: p.deadlines ?? '',
      sourceUrl: p.sourceUrl, audience: p.audience, category: p.category,
    };
    this.form.setValue(this.base);
    this.channels.set(p.suggestedChannels);
    this.baseChannels = [...p.suggestedChannels].sort().join();
  }

  protected toggle(c: string): void { this.channels.update((l) => (l.includes(c) ? l.filter((x) => x !== c) : [...l, c])); }

  protected problem(key: keyof typeof this.form.controls): string {
    const e = this.form.controls[key].errors;
    if (!this.submitted() || !e) return '';
    return this.i18n.translate(e['required'] ? 'app.required' : e['plain'] ? 'veteransDesk.postForm.plain' : e['url'] ? 'veteransDesk.postForm.badUrl' : 'veteransDesk.postForm.tooLong');
  }

  protected save(): void {
    this.submitted.set(true);
    if (this.saving()) return;
    if (this.form.invalid) { this.error.set(this.i18n.translate('veteransDesk.checkFields')); return; }
    const v = this.form.getRawValue();
    const p = this.post();
    const channels = [...this.channels()];
    const send = (key: keyof typeof v): string | null => (p && v[key] === this.base[key] ? null : v[key].trim());
    const body = {
      title: send('title'), whatHappened: send('whatHappened'), forWhom: send('forWhom'), whatYouGet: send('whatYouGet'), whatToDo: send('whatToDo'),
      // Порожній рядок у правці стирає строки, у новому матеріалі їх просто немає.
      deadlines: p ? send('deadlines') : v.deadlines.trim() || null,
      sourceUrl: send('sourceUrl'), audience: send('audience'), category: send('category'),
      suggestedChannels: p ? ([...channels].sort().join() === this.baseChannels ? null : channels) : channels.length ? channels : null, version: p?.version ?? null,
    };
    this.saving.set(true);
    this.error.set('');
    const call = p ? this.api.updateVeteranPost({ id: p.id, body }, quiet()) : this.api.createVeteranPost({ 'Idempotency-Key': this.attempt.keyFor(body), body }, quiet());
    call.subscribe({
      next: (r) => { this.toast.success(this.i18n.translate('veteransDesk.postForm.done')); this.saved.emit(r); },
      error: (e: unknown) => { this.saving.set(false); this.error.set(deskError(this.i18n, e)); if (isStale(e)) this.stale.emit(); },
    });
  }
}

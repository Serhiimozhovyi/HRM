import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { IFormFile, MaterialDto, PsychologyService, TopicDto } from 'api';
import { Observable, concatMap, of, tap } from 'rxjs';
import { UiButton, UiDrawer, UiFormField, UiToastService } from 'ui';
import { PSYCH_STYLES, trimOrNull } from './psych-common';

export const MATERIAL_KINDS = ['recommendation', 'exercise', 'memo', 'infographic', 'video', 'audio'] as const;

/** Створення й редагування матеріалу бібліотеки. Файл іде окремим запитом після збереження полів. */
@Component({
  selector: 'app-material-editor',
  imports: [ReactiveFormsModule, TranslocoPipe, UiButton, UiDrawer, UiFormField],
  template: `
    <ui-drawer [title]="(material() ? 'psych.materials.edit' : 'psych.materials.add') | transloco" [width]="620" (closed)="closed.emit(changed())">
      <form class="stack" [formGroup]="form" (ngSubmit)="save()" id="material-form">
        <p class="notice warn">{{ 'psych.materials.noPersonal' | transloco }}</p>
        <ui-form-field #n [label]="'psych.materials.field.title' | transloco" [required]="true"
                       [error]="invalid('title') ? ('psych.materials.titleRequired' | transloco) : ''">
          <input [id]="n.controlId" maxlength="200" formControlName="title" data-test="m-title" />
        </ui-form-field>
        <div class="grid2">
          <ui-form-field #k [label]="'psych.materials.field.kind' | transloco" [required]="true">
            <select [id]="k.controlId" formControlName="kind" data-test="m-kind">
              @for (x of kinds; track x) { <option [value]="x">{{ 'psych.materials.kind.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #t [label]="'psych.materials.field.topic' | transloco" [required]="true"
                         [error]="invalid('topicCode') ? ('psych.materials.topicRequired' | transloco) : ''">
            <select [id]="t.controlId" formControlName="topicCode" data-test="m-topic">
              <option value="">{{ 'psych.materials.pickTopic' | transloco }}</option>
              @for (x of choices(); track x.code) { <option [value]="x.code">{{ x.title }}</option> }
            </select>
          </ui-form-field>
        </div>
        <ui-form-field #s [label]="'psych.materials.field.summary' | transloco">
          <input [id]="s.controlId" maxlength="500" formControlName="summary" data-test="m-summary" />
        </ui-form-field>
        <ui-form-field #b [label]="'psych.materials.field.body' | transloco">
          <textarea [id]="b.controlId" maxlength="20000" rows="10" formControlName="body" data-test="m-body"></textarea>
        </ui-form-field>
        <ui-form-field #l [label]="'psych.materials.field.link' | transloco" [hint]="'psych.materials.linkHint' | transloco"
                       [error]="invalid('link') ? ('psych.materials.linkInvalid' | transloco) : ''">
          <input [id]="l.controlId" type="url" maxlength="2000" formControlName="link" data-test="m-link" />
        </ui-form-field>
        <ui-form-field #f [label]="'psych.materials.field.file' | transloco" [hint]="'psych.materials.fileHint' | transloco">
          <input [id]="f.controlId" type="file" accept=".pdf,.docx,.jpg,.png" (change)="pick($any($event.target).files)" data-test="m-file" />
        </ui-form-field>
        @if (current()?.fileName; as name) {
          <p class="row small">{{ 'psych.materials.currentFile' | transloco }}: {{ name }}
            <button uiButton size="sm" variant="ghost" type="button" [disabled]="saving()" (click)="removeFile()" data-test="m-file-remove">{{ 'psych.materials.removeFile' | transloco }}</button></p>
        }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="material-form" [disabled]="saving()" data-test="m-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit(changed())">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MaterialEditor implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly material = input<MaterialDto | null>(null);
  readonly topics = input.required<TopicDto[]>();
  /** true: щось збережено, список треба перечитати. */
  readonly closed = output<boolean>();

  protected readonly kinds = MATERIAL_KINDS;
  protected readonly current = signal<MaterialDto | null>(null);
  protected readonly changed = signal(false);
  protected readonly saving = signal(false);
  protected readonly submitted = signal(false);
  private file: File | null = null;
  protected readonly choices = computed(() => this.topics().filter((t) => t.active || t.code === this.material()?.topicCode));

  protected readonly form = new FormGroup({
    title: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] }),
    kind: new FormControl<string>('recommendation', { nonNullable: true }),
    topicCode: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    summary: new FormControl('', { nonNullable: true }),
    body: new FormControl('', { nonNullable: true }),
    link: new FormControl('', { nonNullable: true, validators: [Validators.pattern(/^\s*https:\/\/\S+\s*$/)] }),
  });

  ngOnInit(): void {
    const m = this.material();
    if (!m) return;
    this.current.set(m);
    this.form.setValue({ title: m.title, kind: m.kind, topicCode: m.topicCode, summary: m.summary ?? '', body: m.body ?? '', link: m.link ?? '' });
  }

  protected invalid(name: 'title' | 'topicCode' | 'link'): boolean { return this.submitted() && this.form.controls[name].invalid; }
  protected pick(files: FileList | null): void { this.file = files?.[0] ?? null; }

  protected save(): void {
    this.submitted.set(true);
    if (this.form.invalid || this.saving()) return;
    this.saving.set(true);
    // Новий файл — перед полями: інакше опублікований матеріал, у якому текст міняють на файл, на мить став би порожнім і сервер відмовив би.
    const before = this.current();
    const flow: Observable<MaterialDto> = before && this.file ? this.upload(before.id).pipe(concatMap((m) => this.write(m)))
      : this.write(before).pipe(concatMap((m) => (this.file ? this.upload(m.id) : of(m))));
    flow.subscribe({
      next: () => { this.toast.success(this.i18n.translate('psych.materials.saved')); this.closed.emit(true); },
      // Причину показує перехоплювач; форма лишається відкритою. Уже збережене (current) не створиться вдруге.
      error: () => this.saving.set(false),
    });
  }

  protected removeFile(): void {
    const m = this.current();
    if (!m || this.saving()) return;
    this.saving.set(true);
    this.api.deletePsychMaterialFile({ id: m.id }).subscribe({
      next: (r) => { this.keep(r); this.saving.set(false); },
      error: () => this.saving.set(false),
    });
  }

  private write(m: MaterialDto | null): Observable<MaterialDto> {
    const v = this.form.getRawValue();
    const body = {
      title: v.title.trim(), kind: v.kind, topicCode: v.topicCode, summary: trimOrNull(v.summary), body: trimOrNull(v.body), link: trimOrNull(v.link),
      version: m?.version ?? null,
    };
    return (m ? this.api.updatePsychMaterial({ id: m.id, body }) : this.api.createPsychMaterial({ body })).pipe(tap((r) => this.keep(r)));
  }

  private upload(id: string): Observable<MaterialDto> {
    return this.api.uploadPsychMaterialFile({ id, body: { file: this.file as unknown as IFormFile } }).pipe(tap((r) => { this.file = null; this.keep(r); }));
  }

  private keep(m: MaterialDto): void { this.current.set(m); this.changed.set(true); }
}

import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranPostDto, VeteranPublicationDto, VeteransService } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiDialog, UiDrawer, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { quiet } from '../hr-control/control-common';
import { VETERAN_CHANNELS } from './veteran-actions';
import { VeteranPostForm } from './veteran-post-form';
import { DESK_STYLES, POST_TONE, PUBLICATION_TONE, deskError, httpStatus, isStale } from './veterans-desk';

/**
 * Матеріал повністю: зміст, перегляд для каналу, погодження чи відхилення людиною, публікації й історія.
 * Погоджується саме та версія, що на екрані: якщо її змінили, сервер відмовляє, а панель показує новий текст.
 */
@Component({
  selector: 'app-veteran-post-panel',
  imports: [TranslocoPipe, KyivDatePipe, UiDrawer, UiDialog, UiButton, UiFormField, UiStatusBadge, VeteranPostForm],
  template: `
    @if (editing() && post(); as p) {
      <app-veteran-post-form [post]="p" (closed)="editing.set(false)" (saved)="edited($event)" (stale)="load()" />
    } @else {
      <ui-drawer [title]="post()?.title ?? ('veteransDesk.posts.one' | transloco)" (closed)="closed.emit()">
        @if (post(); as p) {
          <div class="row"><ui-status-badge [tone]="tone(p.status)">{{ 'veteransDesk.postStatuses.' + p.status | transloco }}</ui-status-badge>
            <span class="ui-mute">{{ 'veterans.work.origins.' + p.origin | transloco }} · {{ p.createdAt | kyivDate: true }}</span></div>
          @if (error() && !dialog()) { <p class="err" role="alert" data-test="panel-error">{{ error() }}</p> }
          <dl data-test="panel-content">
            @for (f of content(); track f.key) { <dt>{{ 'veteransDesk.postForm.' + f.key | transloco }}</dt><dd class="pre">{{ f.text }}</dd> }
            <dt>{{ 'veterans.work.audience' | transloco }}</dt><dd>{{ 'veterans.work.audiences.' + p.audience | transloco }}</dd>
            <dt>{{ 'veteransDesk.posts.category' | transloco }}</dt><dd>{{ 'veteransDesk.postCategories.' + p.category | transloco }}</dd>
            <dt>{{ 'veteransDesk.postForm.sourceUrl' | transloco }}</dt><dd><a [href]="p.sourceUrl" target="_blank" rel="noopener noreferrer">{{ p.foundItem?.sourceName || p.sourceUrl }}</a></dd>
            @if (p.foundItem; as i) { <dt>{{ 'veteransDesk.posts.found' | transloco }}</dt><dd>{{ i.title }} · {{ i.foundAt | kyivDate }} · {{ 'veteransDesk.values.' + i.value | transloco }}</dd> }
            @if (p.reviewedBy) { <dt>{{ 'veteransDesk.posts.reviewed' | transloco }}</dt><dd>{{ p.reviewedBy.name }}, {{ p.reviewedAt | kyivDate: true }}</dd> }
            @if (p.rejectReason) { <dt>{{ 'veteransDesk.posts.rejectReason' | transloco }}</dt><dd>{{ p.rejectReason }}</dd> }
          </dl>

          <section class="card">
            <h2>{{ 'veteransDesk.preview.title' | transloco }}</h2>
            <div class="row">
              @for (c of channelList; track c) { <button uiButton size="sm" type="button" [attr.aria-pressed]="preview()?.channel === c" (click)="show(c)" [attr.data-test]="'preview-' + c">{{ 'veterans.work.channel.' + c | transloco }}</button> }
            </div>
            @if (preview(); as v) {
              <pre data-test="preview-text">{{ v.text }}</pre>
              <div class="row"><button uiButton size="sm" type="button" (click)="copy(v.text)" data-test="preview-copy">{{ 'veteransDesk.preview.copy' | transloco }}</button></div>
            }
          </section>

          @if (p.status === 'draft') {
            <fieldset class="card">
              <legend>{{ 'veteransDesk.posts.whereTo' | transloco }}</legend>
              @for (c of channelList; track c) {
                <label class="check"><input type="checkbox" [checked]="channels().includes(c)" (change)="toggle(c)" [attr.data-test]="'channel-' + c" />{{ 'veteransDesk.channelHow.' + c | transloco }}</label>
              }
            </fieldset>
          }
          @if (p.publications.length) {
            <section class="card">
              <h2>{{ 'veteransDesk.publications.title' | transloco }}</h2>
              @for (x of p.publications; track x.id) {
                <div class="row" data-test="publication">
                  <span class="grow">{{ 'veterans.work.channel.' + x.channel | transloco }}
                    @if (x.recipientsCount !== null) { · {{ 'veteransDesk.publications.recipients' | transloco: { n: x.recipientsCount } }} }
                    @if (x.doneAt) { · {{ x.doneAt | kyivDate: true }} }
                    @if (link(x); as url) { · <a [href]="url" target="_blank" rel="noopener noreferrer">{{ 'veteransDesk.publications.open' | transloco }}</a> }</span>
                  <ui-status-badge [tone]="pubTone(x.status)">{{ 'veteransDesk.publicationStatuses.' + x.status | transloco }}</ui-status-badge>
                  @if (x.channel === 'telegram' && (x.status === 'pending' || x.status === 'failed')) { <button uiButton size="sm" type="button" (click)="ask('done', x)" data-test="publication-done">{{ 'veteransDesk.publications.done' | transloco }}</button> }
                  @if (x.status === 'failed') { <button uiButton size="sm" type="button" (click)="ask('resend', x)" data-test="publication-retry">{{ 'veteransDesk.publications.retry' | transloco }}</button> }
                </div>
                @if (x.channel === 'telegram' && x.status === 'pending') { <p class="ui-mute">{{ 'veteransDesk.publications.manualHint' | transloco }}</p> }
                @if (x.channel === 'telegram' && x.status === 'failed') { <p class="ui-mute" data-test="publication-failed">{{ failure(x) }}</p> }
              }
            </section>
          }
          <section class="card">
            <h2>{{ 'veteransDesk.card.history' | transloco }}</h2>
            @for (h of p.history; track $index) {
              <div>{{ h.at | kyivDate: true }} · {{ 'veteransDesk.postEvents.' + h.kind | transloco }}@if (h.channel) { ({{ 'veterans.work.channel.' + h.channel | transloco }}) } · <span class="ui-mute">{{ h.actor?.name ?? ('veteransDesk.system' | transloco) }}</span></div>
            }
          </section>
        } @else if (error()) {
          <p class="err" role="alert" data-test="panel-load-error">{{ error() }}</p>
          <div class="row"><button uiButton type="button" (click)="load()">{{ 'veteransDesk.retry' | transloco }}</button></div>
        } @else { <p class="ui-mute">{{ 'app.loading' | transloco }}</p> }
        <div uiDrawerActions class="row">
          @if (post()?.status === 'draft') {
            <button uiButton variant="primary" type="button" [disabled]="!channels().length" (click)="ask('approve')" data-test="post-approve">{{ 'veteransDesk.approve.button' | transloco }}</button>
            <button uiButton type="button" (click)="startEdit()" data-test="post-edit">{{ 'veteransDesk.posts.edit' | transloco }}</button>
            <button uiButton variant="ghost" type="button" (click)="ask('reject')" data-test="post-reject">{{ 'veteransDesk.reject.button' | transloco }}</button>
          }
        </div>
      </ui-drawer>
    }
    @if (dialog(); as d) {
      <ui-dialog [title]="'veteransDesk.' + d.kind + '.title' | transloco" (closed)="dialog.set(null)">
        <p>{{ 'veteransDesk.' + d.kind + (d.kind === 'resend' && d.publication?.channel === 'telegram' ? '.textTelegram' : '.text') | transloco: { channels: channelNames() } }}</p>
        @if (d.kind === 'reject' || d.kind === 'done') {
          <ui-form-field #t [label]="'veteransDesk.' + d.kind + '.field' | transloco" [required]="d.kind === 'reject'">
            <input [id]="t.controlId" type="text" [attr.maxlength]="d.kind === 'reject' ? 300 : 2000" [value]="text()" (input)="text.set($any($event.target).value)" data-test="dialog-text" />
          </ui-form-field>
        }
        @if (error()) { <p class="err" role="alert" data-test="dialog-error">{{ error() }}</p> }
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="dialog.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy() || (d.kind === 'reject' && !text().trim())" (click)="confirm()" data-test="dialog-confirm">{{ 'veteransDesk.' + d.kind + '.button' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: `${DESK_STYLES} .card { margin: 0; } fieldset { margin: 0; } legend { font-weight: 600; padding: 0 4px; } .pre { white-space: pre-wrap; } .grow { flex: 1; }
    pre { white-space: pre-wrap; overflow-wrap: anywhere; font: 13px var(--ui-sans); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 10px 12px; margin: 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranPostPanel {
  readonly postId = input.required<string>();
  readonly closed = output<void>();
  /** Матеріал змінився: список перечитується. */
  readonly changed = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly channelList = VETERAN_CHANNELS;
  protected readonly post = signal<VeteranPostDto | null>(null);
  protected readonly preview = signal<{ channel: string; text: string } | null>(null);
  protected readonly channels = signal<readonly string[]>([]);
  protected readonly editing = signal(false);
  protected readonly dialog = signal<{ kind: 'approve' | 'reject' | 'done' | 'resend'; publication?: VeteranPublicationDto } | null>(null);
  protected readonly text = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly content = computed(() => {
    const p = this.post();
    return p ? (['whatHappened', 'forWhom', 'whatYouGet', 'whatToDo', 'deadlines'] as const).map((key) => ({ key, text: p[key] ?? '' })).filter((x) => x.text) : [];
  });
  private seq = 0;

  constructor() {
    effect(() => { this.postId(); untracked(() => { this.post.set(null); this.editing.set(false); this.dialog.set(null); this.error.set(''); this.load(); }); });
  }

  protected tone(s: string) { return POST_TONE[s] ?? 'neutral'; }
  protected pubTone(s: string) { return PUBLICATION_TONE[s] ?? 'neutral'; }
  /** Лише https: посилання вводила людина. */
  protected link(x: VeteranPublicationDto): string | null { return x.externalUrl?.startsWith('https://') ? x.externalUrl : null; }
  /** Чому бот не опублікував: відомі причини — своїм текстом, решта — загальним. */
  protected failure(x: VeteranPublicationDto): string {
    const known = ['telegram_unknown', 'telegram_disabled', 'telegram_no_channel', 'telegram_too_long'].includes(x.failureReason ?? '') ? x.failureReason : 'other';
    return this.i18n.translate(`veteransDesk.publications.failure.${known}`);
  }
  protected channelNames(): string { return this.channels().map((c) => this.i18n.translate(`veterans.work.channel.${c}`)).join(', '); }
  protected toggle(c: string): void { this.channels.update((l) => (l.includes(c) ? l.filter((x) => x !== c) : [...l, c])); }

  /** Перечитати; повідомлення про конфлікт, якщо воно є, лишається на екрані поруч із новим текстом. */
  protected load(): void {
    const at = ++this.seq;
    this.api.getVeteranPost({ id: this.postId() }, quiet()).subscribe({
      next: (p) => { if (at === this.seq) this.set(p); },
      error: (e: unknown) => { if (at === this.seq) { this.post.set(null); this.dialog.set(null); this.error.set(deskError(this.i18n, e)); } },
    });
  }

  private set(p: VeteranPostDto): void {
    if (this.post()?.id !== p.id) this.channels.set(p.suggestedChannels.filter((c) => (VETERAN_CHANNELS as readonly string[]).includes(c)));
    if (this.post()?.version !== p.version) this.preview.set(null);
    this.post.set(p);
  }

  protected startEdit(): void { this.error.set(''); this.editing.set(true); }
  protected edited(p: VeteranPostDto): void { this.editing.set(false); this.channels.set(p.suggestedChannels); this.set(p); this.changed.emit(); }

  protected show(channel: string): void {
    const id = this.postId(), version = this.post()?.version;
    this.error.set('');
    this.api.previewVeteranPost({ id, channel }, quiet()).subscribe({
      next: (v) => { if (id === this.postId() && version === this.post()?.version) this.preview.set(v); },
      error: (e: unknown) => this.error.set(deskError(this.i18n, e)),
    });
  }

  protected copy(text: string): void {
    void navigator.clipboard.writeText(text).then(
      () => this.toast.success(this.i18n.translate('veteransDesk.preview.copied')), () => this.toast.error(this.i18n.translate('veteransDesk.preview.copyFailed')));
  }

  protected ask(kind: 'approve' | 'reject' | 'done' | 'resend', publication?: VeteranPublicationDto): void { this.text.set(''); this.error.set(''); this.dialog.set({ kind, publication }); }

  protected confirm(): void {
    const d = this.dialog(), p = this.post();
    if (!d || !p || this.busy()) return;
    const text = this.text().trim();
    const id = d.publication?.id ?? '';
    const call: Observable<VeteranPostDto> = d.kind === 'approve' ? this.api.approveVeteranPost({ id: p.id, body: { version: p.version, channels: [...this.channels()] } }, quiet())
      : d.kind === 'reject' ? this.api.rejectVeteranPost({ id: p.id, body: { version: p.version, reason: text } }, quiet())
      : d.kind === 'done' ? this.api.markVeteranPublicationDone({ id, body: { externalUrl: text || null } }, quiet())
      : this.api.retryVeteranPublication({ id }, quiet());
    this.busy.set(true);
    this.error.set('');
    call.subscribe({
      next: (r) => {
        this.busy.set(false);
        this.changed.emit();
        this.toast.success(this.i18n.translate(`veteransDesk.${d.kind}.success`));
        if (r.id !== this.postId()) return;
        this.dialog.set(null);
        this.set(r);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        if (p.id !== this.postId()) return;
        this.error.set(deskError(this.i18n, e));
        const s = httpStatus(e);
        // Конфлікт або невідома відповідь: діалог закриваємо, щоб людина спершу побачила актуальний матеріал.
        if (isStale(e) || s === 409 || s === 0 || s >= 500) { this.dialog.set(null); this.load(); this.changed.emit(); }
      },
    });
  }
}

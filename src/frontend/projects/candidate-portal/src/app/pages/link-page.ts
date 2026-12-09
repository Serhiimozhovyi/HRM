import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Location } from '@angular/common';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PublicQuestionnaireService } from 'portal-api';
import { UiButton, UiFormField } from 'ui';
import { problemOf } from '../core/problem';
import { PageShell } from './page-shell';

type Step = 'start' | 'code' | 'invalid';

/**
 * Вхід за посиланням з листа (`/q#<токен>`): запит коду на email → введення коду → сесія анкети (cookie). Токен — у
 * фрагменті адреси: браузер не надсилає його на сервер (журнали доступу, Referer); сторінка забирає його в пам'ять і
 * прибирає з адресного рядка, а на API передає лише в тілі POST. Відповіді на невідомий, прострочений і відкликаний
 * токен однакові (404), тож сторінка не підказує, що саме не так.
 */
@Component({
  selector: 'portal-link-page',
  imports: [ReactiveFormsModule, TranslocoPipe, UiButton, UiFormField, PageShell],
  template: `
    <portal-page-shell [brand]="'app.name' | transloco">
      <section class="card">
        @switch (step()) {
          @case ('start') {
            <h1>{{ 'link.title' | transloco }}</h1>
            <p>{{ 'link.intro' | transloco }}</p>
            @if (error()) { <p class="error" role="alert" data-test="error">{{ error() }}</p> }
            <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="requestCode()" data-test="request-code">
              {{ 'link.getCode' | transloco }}
            </button>
          }
          @case ('code') {
            <h1>{{ 'link.codeTitle' | transloco }}</h1>
            <p>{{ 'link.codeSent' | transloco }}</p>
            <form (submit)="$event.preventDefault(); confirm()" class="stack" novalidate>
              <ui-form-field #f [label]="'link.code' | transloco" [error]="error()">
                <input [id]="f.controlId" [formControl]="code" inputmode="numeric" autocomplete="one-time-code" maxlength="6"
                       pattern="[0-9]*" class="otp" data-test="code" [attr.aria-invalid]="error() ? 'true' : null" />
              </ui-form-field>
              <button uiButton variant="primary" type="submit" [disabled]="busy()" data-test="confirm">{{ 'link.confirm' | transloco }}</button>
              <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="requestCode()" data-test="resend">
                {{ 'link.resend' | transloco }}
              </button>
            </form>
          }
          @case ('invalid') {
            <h1>{{ 'link.invalidTitle' | transloco }}</h1>
            <p data-test="invalid">{{ 'link.invalid' | transloco }}</p>
          }
        }
      </section>
    </portal-page-shell>
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 24px; display: flex; flex-direction: column; gap: 14px; }
    h1 { font-size: 18px; letter-spacing: -0.01em; }
    p { color: var(--ui-ink-2); }
    .stack { display: flex; flex-direction: column; gap: 12px; }
    .error { color: var(--ui-bad); font-size: 13px; }
    .otp { letter-spacing: 0.4em; font: 600 20px var(--ui-mono); text-align: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LinkPage implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly location = inject(Location);
  private readonly token = signal('');

  private readonly api = inject(PublicQuestionnaireService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);

  protected readonly step = signal<Step>('start');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly code = new FormControl('', { nonNullable: true, validators: [Validators.required] });

  ngOnInit(): void {
    const token = (this.route.snapshot.fragment ?? '').trim();
    if (!token) { this.step.set('invalid'); return; }
    this.token.set(token);
    // Токен не лишається в адресному рядку й історії браузера.
    this.location.replaceState('/q');
  }

  protected requestCode(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.api.requestQuestionnaireCode({ body: { token: this.token() } }).subscribe({
      next: () => { this.busy.set(false); this.code.reset(''); this.step.set('code'); },
      error: (e) => this.fail(e),
    });
  }

  protected confirm(): void {
    const value = this.code.value.trim();
    if (this.busy()) return;
    if (!/^\d{6}$/.test(value)) {
      this.error.set(this.i18n.translate('link.codeFormat'));
      return;
    }
    this.busy.set(true);
    this.error.set('');
    this.api.createQuestionnaireSession({ body: { token: this.token(), code: value } }).subscribe({
      next: () => { this.busy.set(false); void this.router.navigateByUrl('/form'); },
      error: (e) => this.fail(e),
    });
  }

  private fail(err: unknown): void {
    this.busy.set(false);
    const p = problemOf(err);
    if (p.status === 404) { this.step.set('invalid'); return; }
    this.error.set(p.title ?? this.i18n.translate(p.status === 0 ? 'errors.network' : 'errors.generic'));
  }
}

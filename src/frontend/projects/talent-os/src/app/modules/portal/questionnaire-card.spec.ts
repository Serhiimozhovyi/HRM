import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PortalService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { QuestionnaireCard } from './questionnaire-card';

describe('QuestionnaireCard', () => {
  const send = vi.fn();
  function setup(perms: string[], info: unknown, status = 'active', security: unknown = null) {
    send.mockReset().mockReturnValue(of({}));
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: PortalService, useValue: { sendQuestionnaire: send } }] });
    const f = TestBed.createComponent(QuestionnaireCard);
    f.componentRef.setInput('applicationId', 'a1');
    f.componentRef.setInput('info', info);
    f.componentRef.setInput('applicationStatus', status);
    f.componentRef.setInput('security', security);
    return { f, el: f.nativeElement as HTMLElement };
  }
  const info = (status: string) => ({ id: 'q1', status, sentAt: '2026-12-09T10:00:00Z', openedAt: null, submittedAt: null, verifiedAt: null });

  it('рекрутер без анкети: кнопка «Надіслати», запит іде з id заявки', async () => {
    const { f, el } = setup(['portal.questionnaire.send', 'portal.questionnaire.status'], null);
    const changed = vi.fn();
    f.componentInstance.changed.subscribe(changed);
    await f.whenStable();
    expect(el.querySelector('[data-test="questionnaire-none"]')).not.toBeNull();
    (el.querySelector('[data-test="send-questionnaire"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(send).toHaveBeenCalledWith({ applicationId: 'a1' });
    expect(changed).toHaveBeenCalled();
  });

  it('заповнену анкету повторно надіслати не можна; без дозволу кнопки немає; висновок СБ видно', async () => {
    const { f, el } = setup(['portal.questionnaire.status'], info('submitted'), 'active', { conclusion: 'conditional', at: '2026-12-09T10:00:00Z' });
    await f.whenStable();
    expect(el.querySelector('[data-test="send-questionnaire"]')).toBeNull();
    expect(el.querySelector('[data-test="open-questionnaire"]')).toBeNull();
    expect(el.querySelector('[data-test="questionnaire-status"]')!.textContent).toContain('Заповнено');
    expect(el.querySelector('[data-test="security-conclusion"]')!.textContent).toContain('Умовно');
  });
});

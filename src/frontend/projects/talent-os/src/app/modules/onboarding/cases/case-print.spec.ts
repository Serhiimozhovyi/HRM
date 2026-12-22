import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { card, checkpoint, task } from '../../../../testing/onboarding-fixtures';
import { provideTestI18n } from '../../../../testing/test-providers';
import { OnboardingFeatures } from '../onboarding-features';
import { CasePrint } from './case-print';

describe('CasePrint', () => {
  async function setup(getOnboardingCase: () => unknown) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), { provide: OnboardingService, useValue: { getOnboardingCase } },
        { provide: OnboardingFeatures, useValue: { probationOn: signal(true), load: () => Promise.resolve() } },
      ],
    });
    const fixture = TestBed.createComponent(CasePrint);
    fixture.componentRef.setInput('id', 'c1');
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  const full = () => card({
    checkpoints: [checkpoint()], mentorName: 'Наставник Тест',
    tasks: [
      task({ id: 'a', title: 'Прочитати правила', assigneeKind: 'newcomer', assigneeRole: null, comment: 'внутрішній коментар' }),
      task({ id: 'b', title: 'Ноутбук' }),
      task({ id: 'c', title: 'Зайвий пункт', assigneeKind: 'newcomer', status: 'not_needed' }),
    ],
    automationExclusion: { reason: 'причина виключення', excludedAt: '2026-12-20T10:00:00Z', learningLinked: true },
  });

  it('за замовчуванням лише пункти новачка, з місцем для підписів і без зайвих даних', async () => {
    const { el } = await setup(() => of(full()));
    const text = el.querySelector('[data-test="sheet"]')!.textContent!;
    expect(text).toContain('Прочитати правила');
    expect(text).not.toContain('Ноутбук');
    expect(text).not.toContain('Зайвий пункт');
    expect(text).not.toContain('внутрішній коментар');
    expect(text).not.toContain('причина виключення');
    expect(text).not.toContain('nc@example.test');
    expect(el.querySelectorAll('.signer').length).toBe(4);
    expect(el.querySelector('[data-test="print-checkpoints"]')).not.toBeNull();
  });

  it('можна показати всі пункти й надрукувати', async () => {
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const { el, fixture } = await setup(() => of(full()));
    el.querySelector<HTMLInputElement>('[data-test="print-all"]')!.click();
    await fixture.whenStable();
    expect(el.textContent).toContain('Ноутбук');
    el.querySelector<HTMLButtonElement>('[data-test="print"]')!.click();
    expect(print).toHaveBeenCalledTimes(1);
    print.mockRestore();
  });

  it('недоступна справа й збій показують різні стани', async () => {
    let status = 500;
    const { el, fixture } = await setup(() => throwError(() => new HttpErrorResponse({ status })));
    status = 404;
    el.querySelector<HTMLButtonElement>('[data-test="print-retry"]')!.click();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="print-retry"]')).toBeNull();
    expect(el.querySelector('ui-empty-state')).not.toBeNull();
  });
});

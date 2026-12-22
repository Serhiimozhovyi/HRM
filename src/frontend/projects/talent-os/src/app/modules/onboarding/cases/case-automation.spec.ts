import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { CaseCardDto, OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { card } from '../../../../testing/onboarding-fixtures';
import { provideTestI18n } from '../../../../testing/test-providers';
import { CaseAutomation } from './case-automation';

const EXCLUDED = { reason: 'Навчається за паперовою програмою', excludedAt: '2026-12-20T10:00:00Z', learningLinked: true };

describe('CaseAutomation', () => {
  async function setup(over: Partial<CaseCardDto>, api: Record<string, unknown> = {}) {
    TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: OnboardingService, useValue: api }] });
    const fixture = TestBed.createComponent(CaseAutomation);
    fixture.componentRef.setInput('card', card(over));
    const updated = vi.fn();
    const stale = vi.fn();
    fixture.componentInstance.updated.subscribe(updated);
    fixture.componentInstance.stale.subscribe(stale);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const click = async (test: string) => { el.querySelector<HTMLElement>(`[data-test="${test}"]`)!.click(); await fixture.whenStable(); };
    return { fixture, el, updated, stale, click };
  }

  it('без права на дію й без виключення нічого не показує', async () => {
    const { el } = await setup({ canExcludeFromAutomation: false });
    expect(el.querySelector('.notice')).toBeNull();
  });

  it('виключення вимагає причини й віддає оновлену картку', async () => {
    const exclude = vi.fn(() => of(card({ automationExclusion: EXCLUDED })));
    const { el, updated, click, fixture } = await setup({ canExcludeFromAutomation: true }, { excludeOnboardingFromAutomation: exclude });
    await click('automation-exclude');
    await click('reason-confirm');
    expect(exclude).not.toHaveBeenCalled();
    const text = el.querySelector<HTMLTextAreaElement>('[data-test="reason-text"]')!;
    expect(text.getAttribute('maxlength')).toBe('500');
    text.value = ' Паперова програма ';
    text.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    await click('reason-confirm');
    expect(exclude).toHaveBeenCalledWith({ id: 'c1', body: { reason: 'Паперова програма' } });
    expect(updated).toHaveBeenCalledTimes(1);
  });

  it('керівник бачить стан і причину без кнопки; без зв’язку з обліком є пояснення', async () => {
    const { el } = await setup({ automationExclusion: { ...EXCLUDED, learningLinked: false }, canExcludeFromAutomation: false });
    expect(el.querySelector('[data-test="automation-reason"]')?.textContent).toContain('паперовою програмою');
    expect(el.querySelector('[data-test="automation-not-linked"]')).not.toBeNull();
    expect(el.querySelector('[data-test="automation-resume"]')).toBeNull();
  });

  it('повернення підтверджують; 409 перечитує справу', async () => {
    const resume = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 409 })));
    const { updated, stale, click } = await setup({ automationExclusion: EXCLUDED, canExcludeFromAutomation: true }, { resumeOnboardingAutomation: resume });
    await click('automation-resume');
    expect(resume).not.toHaveBeenCalled();
    await click('reason-confirm');
    expect(resume).toHaveBeenCalledWith({ id: 'c1' });
    expect(updated).not.toHaveBeenCalled();
    expect(stale).toHaveBeenCalledTimes(1);
  });
});

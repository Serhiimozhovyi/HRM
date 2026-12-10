import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { OffboardingService, OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { exitReference } from '../../../../testing/offboarding-fixtures';
import { TemplateList } from './template-list';

const tpl = (over: Record<string, unknown> = {}) => ({
  id: 't1', name: 'За замовчуванням', isDefault: true, active: true, itemCount: 9, positionId: null, positionName: null, departmentId: null, items: [], process: 'onboarding', ...over,
});

describe('TemplateList', () => {
  const list = vi.fn();

  async function setup(perms: string[], process?: string) {
    list.mockReset();
    list.mockImplementation((p?: { process?: string }) => of(p?.process === 'offboarding' ? [tpl({ id: 't2', name: 'Обхідний лист (за замовчуванням)', process: 'offboarding' })] : [tpl()]));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: OnboardingService, useValue: { listOnboardingTemplates: list } },
        { provide: OffboardingService, useValue: { getExitReference: () => of(exitReference()) } }],
    });
    const fixture = TestBed.createComponent(TemplateList);
    if (process) fixture.componentRef.setInput('process', process);
    await fixture.whenStable();
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('кадровик з доступом до звільнення перемикає «Прийом / Звільнення»: запит несе процес', async () => {
    const { fixture, el } = await setup(['onboarding.template.read', 'onboarding.template.manage', 'offboarding.case.read']);
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ process: 'onboarding' }));
    expect(el.textContent).toContain('За замовчуванням');
    (el.querySelector('[data-test="process-offboarding"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ process: 'offboarding' }));
    expect(el.textContent).toContain('Обхідний лист (за замовчуванням)');
    expect(el.querySelector('h1, [role="heading"]')?.textContent ?? el.textContent).toContain('Шаблони обхідного листа');
  });

  it('`?process=offboarding` відкриває звільнення одразу; без права на звільнення перемикача немає', async () => {
    const start = await setup(['onboarding.template.read', 'offboarding.case.read'], 'offboarding');
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ process: 'offboarding' }));
    expect(start.el.querySelector('[data-test="process-onboarding"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const plain = await setup(['onboarding.template.read'], 'offboarding');
    expect(plain.el.querySelector('[data-test="process-offboarding"]')).toBeNull();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ process: 'onboarding' }));
  });
});

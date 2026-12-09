import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { OnboardingService, OrgService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { reference } from '../../../../testing/onboarding-fixtures';
import { TemplateEdit } from './template-edit';

const template = {
  id: 'tpl1', name: 'Агроном', positionId: 'p1', positionName: 'Агроном', departmentId: null, isDefault: false, active: true, itemCount: 1,
  items: [{ id: 'i1', phase: 'preboarding', category: 'account', title: 'Обліковий запис і пошта', description: null, assigneeKind: 'role', assigneeRole: 'it_admin', offsetDays: -2, requiresApproval: false, sortOrder: 1, processStep: 6 }],
};

describe('TemplateEdit', () => {
  const update = vi.fn(() => of(template));
  const create = vi.fn(() => of(template));

  async function setup(id: string | undefined, perms = ['onboarding.template.read', 'onboarding.template.manage']) {
    update.mockClear(); create.mockClear();
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: OnboardingService, useValue: { getOnboardingReference: () => of(reference()), getOnboardingTemplate: () => of(template), updateOnboardingTemplate: update, createOnboardingTemplate: create } },
        { provide: OrgService, useValue: { listDepartments: () => of([]), listStaffingUnits: () => of([{ id: 's1', positionId: 'p1', positionName: 'Агроном' }]) } }],
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(TemplateEdit);
    if (id) fixture.componentRef.setInput('id', id);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('завантажує шаблон, дозволяє додати пункт і зберігає тіло з пунктами', async () => {
    const { fixture, el } = await setup('tpl1');
    expect((el.querySelector('[data-test="template-name"]') as HTMLInputElement).value).toBe('Агроном');
    expect(el.querySelectorAll('[data-test^="item-"].item').length).toBe(1);
    (el.querySelector('[data-test="item-add"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const titles = el.querySelectorAll('[data-test="item-title"]');
    expect(titles.length).toBe(2);
    (titles[1] as HTMLInputElement).value = 'Спецодяг'; titles[1].dispatchEvent(new Event('input'));
    (el.querySelector('[data-test="template-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const body = (update.mock.calls[0] as unknown as [{ id: string; body: { items: { title: string; assigneeRole: string | null }[]; positionId: string } }])[0];
    expect(body.id).toBe('tpl1');
    expect(body.body.positionId).toBe('p1');
    expect(body.body.items.map((i) => i.title)).toEqual(['Обліковий запис і пошта', 'Спецодяг']);
    expect(body.body.items[0].assigneeRole).toBe('it_admin');
  });

  it('новий шаблон без назви не зберігається', async () => {
    const { fixture, el } = await setup(undefined);
    (el.querySelector('[data-test="template-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(create).not.toHaveBeenCalled();
    expect(el.textContent).toContain("Обов'язкове поле");
  });

  it('без права керування — лише перегляд', async () => {
    const { el } = await setup('tpl1', ['onboarding.template.read']);
    expect(el.querySelector('[data-test="template-save"]')).toBeNull();
    expect(el.querySelector('[data-test="item-add"]')).toBeNull();
  });
});

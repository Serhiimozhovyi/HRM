import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { OnboardingService, OrgService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { reference } from '../../../../testing/onboarding-fixtures';
import { ProposalCreate } from './proposal-create';
import { ProposalList } from './proposal-list';
import { ProposalPage, diffItems } from './proposal-page';

const item = (title: string, over: Record<string, unknown> = {}) => ({
  id: title, phase: 'preboarding', category: 'account', title, description: null, assigneeKind: 'role', assigneeRole: 'it_admin', offsetDays: -2,
  requiresApproval: false, sortOrder: 1, processStep: null, documentRequired: false, ...over,
});
const base = { id: 't0', name: 'За замовчуванням', process: 'onboarding', positionId: null, positionName: null, departmentId: null, isDefault: true, active: true, itemCount: 2, items: [item('Пошта'), item('Ноутбук')] };
const proposal = (over: Record<string, unknown> = {}) => ({
  id: 'pr1', departmentId: 'd1', departmentName: 'Вигаданий відділ', positionId: null, positionName: null, status: 'pending', comment: 'Треба спецодяг', proposedByName: 'Керівник Вигаданий',
  proposedAt: '2026-12-22T10:00:00Z', decidedByName: null, decidedAt: null, decisionComment: null, templateId: null, canDecide: false, canWithdraw: false, ...over,
});
const card = (over: Record<string, unknown> = {}) => ({ proposal: proposal(over), items: [item('Пошта', { offsetDays: -5 }), item('Спецодяг')], current: base, currentStamp: 'S1' });

describe('Пропозиції до планів адаптації', () => {
  async function setup<T>(type: Type<T>, api: Record<string, unknown>, perms: string[], id?: string) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: OnboardingService, useValue: { getOnboardingReference: () => of(reference()), ...api } },
        { provide: OrgService, useValue: { listDepartments: () => of([{ id: 'd1', name: 'Вигаданий відділ' }]), listStaffingUnits: () => of([{ id: 's1', positionId: 'p1', positionName: 'Агроном' }]) } }],
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(type);
    if (id) fixture.componentRef.setInput('id', id);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const q = (t: string) => el.querySelector<HTMLElement>(`[data-test="${t}"]`);
    const act = async (t: string, value?: string) => {
      const x = q(t) as HTMLInputElement;
      if (value === undefined) x.click(); else { x.value = value; x.dispatchEvent(new Event(x.tagName === 'SELECT' ? 'change' : 'input')); }
      await fixture.whenStable();
    };
    return { el, q, act, navigate };
  }

  it('керівник починає з чинного плану, змінює пункти й надсилає з поясненням', async () => {
    const getBase = vi.fn(() => of(base));
    const create = vi.fn(() => of(card({ canWithdraw: true })));
    const p = await setup(ProposalCreate, { getTemplateProposalBase: getBase, createTemplateProposal: create }, ['onboarding.template.propose']);
    expect(p.q('proposal-pick')).not.toBeNull();
    await p.act('proposal-department', 'd1');
    await p.act('proposal-position', 'p1');
    expect(getBase).toHaveBeenLastCalledWith({ departmentId: 'd1', positionId: 'p1' });
    await p.act('item-remove');
    await p.act('proposal-save');
    expect(create).not.toHaveBeenCalled();
    expect(p.el.textContent).toContain("Обов'язкове поле");
    await p.act('proposal-comment', ' Пошту робить ІТ ');
    await p.act('item-add');
    await p.act('proposal-save');
    expect(create, 'пункт без назви не надсилається').not.toHaveBeenCalled();
    expect(p.q('items-invalid')).not.toBeNull();
    const titles = p.el.querySelectorAll<HTMLInputElement>('[data-test="item-title"]');
    titles[1].value = 'Спецодяг'; titles[1].dispatchEvent(new Event('input'));
    await p.act('proposal-save');
    const { body } = (create.mock.calls[0] as unknown as [{ body: { comment: string; positionId: string; items: { title: string }[] } }])[0];
    expect(body).toEqual(expect.objectContaining({ departmentId: 'd1', positionId: 'p1', comment: 'Пошту робить ІТ' }));
    expect(body.items.map((i) => i.title)).toEqual(['Ноутбук', 'Спецодяг']);
    expect(p.navigate).toHaveBeenCalledWith(['/onboarding/template-proposals', 'pr1']);
  });

  it('різниця: новий, змінений, прибраний; автор може лише відкликати', async () => {
    const p = await setup(ProposalPage, { getTemplateProposal: () => of(card({ canWithdraw: true })) }, ['onboarding.template.propose'], 'pr1');
    expect([...p.el.querySelectorAll('tr[data-change]')].map((r) => r.getAttribute('data-change'))).toEqual(['changed', 'added', 'removed']);
    expect(p.q('proposal-withdraw')).not.toBeNull();
    expect(p.q('proposal-accept')).toBeNull();
    expect(p.q('proposal-reject')).toBeNull();
  });

  it('кадровик відхиляє лише з поясненням; після рішення кнопок немає', async () => {
    const reject = vi.fn(() => of(card({ status: 'rejected', decidedByName: 'Кадровик Вигаданий', decisionComment: 'Є в іншому плані' })));
    const p = await setup(ProposalPage, { getTemplateProposal: () => of(card({ canDecide: true })), rejectTemplateProposal: reject }, ['onboarding.template.manage'], 'pr1');
    await p.act('proposal-reject');
    await p.act('reason-confirm');
    expect(reject).not.toHaveBeenCalled();
    await p.act('reason-text', 'Є в іншому плані');
    await p.act('reason-confirm');
    expect(reject).toHaveBeenCalledWith({ id: 'pr1', body: { comment: 'Є в іншому плані' } });
    expect(p.q('proposal-reject')).toBeNull();
    expect(p.el.textContent).toContain('Кадровик Вигаданий');
    expect(p.el.querySelectorAll('tr[data-change="same"]').length).toBe(2);
  });

  it('кадровик затверджує без коментаря', async () => {
    const accept = vi.fn(() => of(card({ status: 'accepted', templateId: 't9' })));
    const p = await setup(ProposalPage, { getTemplateProposal: () => of(card({ canDecide: true })), acceptTemplateProposal: accept }, ['onboarding.template.manage'], 'pr1');
    await p.act('proposal-accept');
    await p.act('reason-confirm');
    expect(accept).toHaveBeenCalledWith({ id: 'pr1', body: { comment: null, currentStamp: 'S1' } });
    expect(p.q('proposal-template')?.getAttribute('href')).toBe('/onboarding/templates/t9');
  });

  it('список: «Запропонувати» лише в керівника, фільтр за станом', async () => {
    const list = vi.fn(() => of({ items: [proposal()], pending: 1 }));
    const p = await setup(ProposalList, { listTemplateProposals: list }, ['onboarding.template.manage']);
    expect(p.q('proposal-new')).toBeNull();
    expect(p.el.textContent).toContain('Вигаданий відділ');
    expect(p.el.textContent).toContain('Чекає рішення');
    await p.act('filter-status', 'rejected');
    expect(list).toHaveBeenLastCalledWith({ status: 'rejected' });
  });

  it('однакові назви порівнюються по черзі', () => {
    expect(diffItems([item('A'), item('A')] as never, [item('A')] as never).map((r) => r.change)).toEqual(['same', 'added']);
  });
});

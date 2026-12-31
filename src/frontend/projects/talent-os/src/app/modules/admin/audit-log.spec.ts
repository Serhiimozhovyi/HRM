import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AccessService, AuditEntryDto, AuditService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AuditLog, auditChanges } from './audit-log';

const USER = '11111111-1111-1111-1111-111111111111';
const row = (over: Partial<AuditEntryDto> = {}): AuditEntryDto => ({
  id: 'r1', module: 'recruit', entityType: 'Requisition', entityId: 'e1', action: 'update', userId: USER, occurredAt: '2026-12-30T10:00:00Z', correlationId: null,
  changes: { Status: { old: 'draft', new: 'submitted' }, Salary: { masked: true } } as unknown as AuditEntryDto['changes'], ...over,
});

describe('«Журнал змін»', () => {
  const audit = { listAudit: vi.fn() };
  const access = { getAccessUserNames: vi.fn() };

  async function mount(rows: AuditEntryDto[]) {
    audit.listAudit.mockReset().mockReturnValue(of(rows));
    access.getAccessUserNames.mockReset().mockReturnValue(of([{ id: USER, name: 'Вигадана Адміністраторка' }]));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(['audit.read.all']),
        { provide: AuditService, useValue: audit }, { provide: AccessService, useValue: access },
      ],
    });
    const f = TestBed.createComponent(AuditLog);
    await f.whenStable();
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('рядок словами: хто, розділ, що й дія; приховане значення не показує', async () => {
    const { f, el } = await mount([row(), row({ id: 'r2', userId: 'system', entityType: 'НовийТип' })]);
    expect(access.getAccessUserNames).toHaveBeenCalledWith({ body: { ids: [USER] } });
    expect(audit.listAudit).toHaveBeenCalledWith(expect.objectContaining({ peopleOnly: true }));
    const text = el.querySelector('table')!.textContent!;
    for (const t of ['Вигадана Адміністраторка', 'Підбір', 'Заявка на підбір', 'Змінено', 'Система', 'НовийТип']) expect(text).toContain(t);
    el.querySelector<HTMLElement>('tbody tr')!.click();
    await f.whenStable();
    const changes = document.querySelector('[data-test="audit-changes"]')!.textContent!;
    expect(changes).toContain('submitted');
    expect(changes).toContain('значення приховано');
  });

  it('«Історія цього запису» фільтрує за записом, наступна сторінка йде від останнього рядка', async () => {
    const { f, el } = await mount(Array.from({ length: 200 }, (_, i) => row({ id: `r${i}` })));
    el.querySelector<HTMLElement>('tbody tr')!.click();
    await f.whenStable();
    document.querySelector<HTMLElement>('[data-test="audit-of-record"]')!.click();
    await f.whenStable();
    expect(audit.listAudit).toHaveBeenLastCalledWith(expect.objectContaining({ entity: 'Requisition', id: 'e1', before: undefined, peopleOnly: false }));
    const more = Array.from(el.querySelectorAll('button')).find((b) => b.textContent!.includes('Показати ще'))!;
    more.click();
    await f.whenStable();
    expect(audit.listAudit).toHaveBeenLastCalledWith(expect.objectContaining({ id: 'e1', before: '2026-12-30T10:00:00Z', beforeId: 'r199' }));
  });

  it('порожні й складені значення не ламають показ', () => {
    expect(auditChanges(null)).toEqual([]);
    expect(auditChanges({ A: { old: null, new: { x: 1 } } })).toEqual([{ field: 'A', masked: false, before: '—', after: '{"x":1}' }]);
  });
});

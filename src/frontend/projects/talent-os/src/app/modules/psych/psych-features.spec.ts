import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { PsychologyService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth } from '../../../testing/test-providers';
import { PsychFeatures } from './psych-features';

const err = (status: number) => throwError(() => new HttpErrorResponse({ status }));

describe('PsychFeatures', () => {
  function setup(perms: string[], api: Partial<Record<keyof PsychologyService, unknown>>) {
    TestBed.configureTestingModule({ providers: [provideFakeAuth(perms), { provide: PsychologyService, useValue: api }] });
    return TestBed.inject(PsychFeatures);
  }

  it('404 від пробного запиту ховає функцію; без дозволу запит не йде', async () => {
    const staffPublic = vi.fn(() => err(404));
    const dashboard = vi.fn(() => of({}));
    const f = setup(['psych.booking.self'], { listMyPsychMaterials: () => err(404), listPsychStaffPublic: staffPublic, getPsychDashboard: dashboard });
    await f.load();
    expect(f.selfBookingOn()).toBe(false);
    expect(dashboard).not.toHaveBeenCalled();
    expect(f.workspaceOn()).toBe(true); // невідомо = показуємо; бекенд лишається авторитетом
    expect(f.groupsOn()).toBe(false);
  });

  it('«Заходи» — лише після успішної проби самозапису на заходи', async () => {
    const on = setup(['psych.booking.self'], { listMyPsychMaterials: () => err(404), listPsychStaffPublic: () => of([]), listMyPsychGroups: () => of([]) });
    await on.load();
    expect(on.groupsOn()).toBe(true);
    TestBed.resetTestingModule();
    const off = setup(['psych.booking.self'], { listMyPsychMaterials: () => err(404), listPsychStaffPublic: () => of([]), listMyPsychGroups: () => err(404) });
    await off.load();
    expect(off.groupsOn()).toBe(false);
  });

  it('бібліотека матеріалів видима незалежно від самозапису', async () => {
    const f = setup(['psych.booking.self'], { listMyPsychMaterials: () => of([]), listPsychStaffPublic: () => err(404) });
    await f.load();
    expect(f.selfBookingOn()).toBe(false);
    expect(f.materialsOn()).toBe(true);
  });

  it('503 лишає функцію видимою й позначає недоступність; clear() скидає стан', async () => {
    const f = setup(['psych.workspace'], { getPsychDashboard: () => err(503) });
    await f.load();
    expect(f.workspaceOn()).toBe(true);
    expect(f.unavailable()).toBe(true);
    f.clear();
    expect(f.unavailable()).toBe(false);
    expect(f.loaded()).toBe(false);
  });
});

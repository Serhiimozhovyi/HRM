import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { OrgService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { OrgDimensions } from './org-dimensions';

describe('OrgDimensions', () => {
  const data = {
    enterprises: [{ id: 'e1', name: 'ТОВ «Перше»', cluster: null, editable: true }, { id: 'e2', name: 'ТОВ «Друге»', cluster: 'Центр', editable: false }],
    positions: [{ id: 'p1', name: 'Слюсар', category: null, function: null, editable: true, grade: 'G4' }, { id: 'p2', name: 'Директор', category: 'Керівники', function: null, editable: false, grade: null }],
    truncated: false, withoutCategory: 1, clusters: ['Центр'], categories: ['Керівники'],
  };

  function setup(api: Record<string, unknown> = {}) {
    const mocks = { getOrgDimensions: vi.fn(() => of(data)), setEnterpriseCluster: vi.fn(() => of(null)), setPositionCategory: vi.fn(() => of(null)), ...api };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['org.import']), { provide: OrgService, useValue: mocks }] });
    const fixture = TestBed.createComponent(OrgDimensions);
    return { fixture, mocks, el: fixture.nativeElement as HTMLElement };
  }

  it('кластер редагується лише там, де його не дала 1С', async () => {
    const { fixture, mocks, el } = setup();
    await fixture.whenStable();
    const inputs = el.querySelectorAll<HTMLInputElement>('[data-test="dim-cluster"]');
    expect(inputs.length).toBe(1);
    inputs[0].value = ' Північ ';
    el.querySelector<HTMLButtonElement>('[data-test="dim-cluster-save"]')!.click();
    expect(mocks.setEnterpriseCluster).toHaveBeenCalledWith({ body: { ids: ['e1'], value: 'Північ' } });
  });

  it('категорію ставимо вибраним посадам; посади з 1С не вибираються', async () => {
    const { fixture, mocks, el } = setup();
    await fixture.whenStable();
    const save = el.querySelector<HTMLButtonElement>('[data-test="dim-category-save"]')!;
    expect(save.disabled).toBe(true);
    el.querySelector<HTMLInputElement>('[data-test="dim-pick-all"]')!.dispatchEvent(new Event('change'));
    const input = el.querySelector<HTMLInputElement>('[data-test="dim-category"]')!;
    input.value = 'Робітники';
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    save.click();
    expect(mocks.setPositionCategory).toHaveBeenCalledWith({ body: { ids: ['p1'], value: 'Робітники' } });
  });

  it('403 — пояснення замість довідника', async () => {
    const { fixture, el } = setup({ getOrgDimensions: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 403 }))) });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="dim-failed"]')).not.toBeNull();
  });
});

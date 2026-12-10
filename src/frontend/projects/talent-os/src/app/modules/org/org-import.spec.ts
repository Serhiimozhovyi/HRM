import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { OrgService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { OrgImport } from './org-import';

describe('OrgImport: аркуш employment_terms', () => {
  const ok = { importId: 'i1', source: 'file:org', sheets: [{ sheet: 'employees', created: 1, updated: 0 }], errors: [], termsDeleted: 3 };

  function setup(imp: ReturnType<typeof vi.fn>) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['org.import']), { provide: OrgService, useValue: { importOrg: imp } }],
    });
    const fixture = TestBed.createComponent(OrgImport);
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  function pickFile(el: HTMLElement): File {
    const input = el.querySelector('input[type="file"]') as HTMLInputElement;
    const file = new File(['x'], 'org.xlsx');
    Object.defineProperty(input, 'files', { value: { item: () => file }, configurable: true });
    input.dispatchEvent(new Event('change'));
    return file;
  }

  it('підказка про аркуш employment_terms; 409 employment_term_mass_delete → підтвердження → повтор із confirmDeletes і звіт про видалені умови', async () => {
    const conflict = new HttpErrorResponse({ status: 409, error: { code: 'employment_term_mass_delete', title: 'Багато видалень' } });
    const imp = vi.fn((p: { confirmDeletes?: boolean }) => (p.confirmDeletes ? of(ok) : throwError(() => conflict)));
    const { fixture, el } = setup(imp);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="terms-hint"]')?.textContent).toContain('employment_terms');
    const file = pickFile(el);
    (el.querySelector('[data-test="org-upload"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(imp).toHaveBeenLastCalledWith({ body: { file } }, expect.anything());
    expect(el.querySelector('[data-test="org-confirm"]')).not.toBeNull();
    const upload = el.querySelector('[data-test="org-upload"]') as HTMLButtonElement;
    expect(upload.disabled).toBe(true);
    const check = el.querySelector('[data-test="org-confirm-check"]') as HTMLInputElement;
    check.checked = true;
    check.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    upload.click();
    await fixture.whenStable();
    expect(imp).toHaveBeenLastCalledWith({ body: { file }, confirmDeletes: true }, expect.anything());
    expect(el.querySelector('[data-test="org-confirm"]')).toBeNull();
    expect(el.querySelector('[data-test="terms-deleted"]')?.textContent).toContain('3');
  });
});

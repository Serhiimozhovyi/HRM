import { TestBed } from '@angular/core/testing';
import { buildGroup } from './form-builder';
import { QField } from './model';
import { UiQuestionnaireField } from './questionnaire-field';
import { UiQuestionnaireView } from './section-view';

const LIST: QField = { key: 'jobs', label: 'Роботи', type: 'list', items: [{ key: 'employer', label: 'Роботодавець', type: 'text', required: true }] };

describe('UiQuestionnaireField', () => {
  function render(field: QField, data: unknown, errors: Record<string, string[]> = {}) {
    const group = buildGroup([field], data);
    const f = TestBed.createComponent(UiQuestionnaireField);
    f.componentRef.setInput('field', field);
    f.componentRef.setInput('control', group.get(field.key)!);
    f.componentRef.setInput('group', group);
    f.componentRef.setInput('path', `s.${field.key}`);
    f.componentRef.setInput('errors', errors);
    return { f, group, el: f.nativeElement as HTMLElement };
  }

  it('список: додає й видаляє записи, помилка бекенду показується біля поля', async () => {
    const { f, group, el } = render(LIST, { jobs: [{ employer: 'А' }] }, { 's.jobs[0].employer': ['Заповніть поле'] });
    await f.whenStable();
    expect(el.querySelectorAll('[data-test="s.jobs[0]"]').length).toBe(1);
    expect(el.textContent).toContain('Заповніть поле');
    (el.querySelector('[data-test="s.jobs.add"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(el.querySelectorAll('.item').length).toBe(2);
    (el.querySelector('[data-test="s.jobs.remove"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(el.querySelectorAll('.item').length).toBe(1);
    expect(group.dirty).toBe(true);
  });

  it('умовне поле з\'являється, коли сусіднє має потрібне значення', async () => {
    const fields: QField[] = [
      { key: 'kind', label: 'Тип', type: 'text' },
      { key: 'series', label: 'Серія', type: 'text', requiredWhen: { field: 'kind', value: 'paper' } },
    ];
    const group = buildGroup(fields, {});
    const f = TestBed.createComponent(UiQuestionnaireField);
    f.componentRef.setInput('field', fields[1]);
    f.componentRef.setInput('control', group.get('series')!);
    f.componentRef.setInput('group', group);
    f.componentRef.setInput('path', 's.series');
    await f.whenStable();
    expect(f.nativeElement.querySelector('input')).toBeNull();
    group.get('kind')!.setValue('paper');
    await f.whenStable();
    expect(f.nativeElement.querySelector('input')).not.toBeNull();
  });
});

describe('UiQuestionnaireView', () => {
  it('показує підписи, форматує дати й помічає виправлені поля', async () => {
    const f = TestBed.createComponent(UiQuestionnaireView);
    f.componentRef.setInput('section', {
      id: 'p', title: 'П', fields: [
        { key: 'd', label: 'Дата', type: 'date' }, { key: 'g', label: 'Стать', type: 'select', options: [{ value: 'f', label: 'Жіноча' }] },
        { key: 'x', label: 'Порожнє', type: 'text' },
      ],
    });
    f.componentRef.setInput('data', { d: '1990-05-17', g: 'f' });
    f.componentRef.setInput('corrections', ['p.g']);
    await f.whenStable();
    const text = (f.nativeElement as HTMLElement).textContent!;
    expect(text).toContain('17.05.1990');
    expect(text).toContain('Жіноча');
    expect(text).toContain('виправлено кадровиком');
    expect(text).toContain('не вказано');
  });
});

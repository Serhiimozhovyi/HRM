import { FormControl } from '@angular/forms';
import { buildGroup, isDocumentRequired, isFieldVisible, missingRequired, toPayload } from './form-builder';
import { QField } from './model';

const FIELDS: QField[] = [
  { key: 'name', label: 'Ім\'я', type: 'text', required: true },
  { key: 'kind', label: 'Тип', type: 'select', required: true, options: [{ value: 'paper', label: 'Книжечка' }, { value: 'id', label: 'ID' }] },
  { key: 'series', label: 'Серія', type: 'text', requiredWhen: { field: 'kind', value: 'paper' } },
  { key: 'agree', label: 'Згода', type: 'checkbox', required: true },
  { key: 'jobs', label: 'Роботи', type: 'list', items: [{ key: 'employer', label: 'Роботодавець', type: 'text', required: true }] },
];

describe('form-builder', () => {
  it('будує контроли зі значень і прибирає порожні при серіалізації', () => {
    const g = buildGroup(FIELDS, { name: ' Олена ', kind: 'id', jobs: [{ employer: 'ТОВ' }, { employer: '' }] });
    expect(g.get('agree')!.value).toBe(false);
    expect(toPayload(FIELDS, g)).toEqual({ name: 'Олена', kind: 'id', jobs: [{ employer: 'ТОВ' }] });
  });

  it('умовне поле видиме лише коли умова справджується і не потрапляє в payload інакше', () => {
    const g = buildGroup(FIELDS, { name: 'А', kind: 'id', series: 'АА' });
    expect(isFieldVisible(FIELDS[2], g)).toBe(false);
    expect(toPayload(FIELDS, g)['series']).toBeUndefined();
    (g.get('kind') as FormControl).setValue('paper');
    expect(isFieldVisible(FIELDS[2], g)).toBe(true);
    expect(toPayload(FIELDS, g)['series']).toBe('АА');
  });

  it('прапорець false не надсилається; підрахунок незаповнених обов\'язкових', () => {
    const g = buildGroup(FIELDS, { name: 'А' });
    expect(toPayload(FIELDS, g)['agree']).toBeUndefined();
    expect(missingRequired(FIELDS, g)).toBe(2); // kind, agree
    (g.get('kind') as FormControl).setValue('paper');
    expect(missingRequired(FIELDS, g)).toBe(2); // kind заповнено, але тепер потрібна серія: серія, agree
  });

  it('обов\'язковість документа залежить від поля іншого розділу', () => {
    const forms = { personal: buildGroup([{ key: 'passport_type', label: 'Т', type: 'text' }], { passport_type: 'id_card' }) };
    const kind = { code: 'id_card', label: 'ID', requiredWhen: { field: 'passport_type', value: 'id_card', section: 'personal' } };
    expect(isDocumentRequired(kind, forms, 'documents')).toBe(true);
    expect(isDocumentRequired({ ...kind, requiredWhen: { ...kind.requiredWhen, value: 'paper' } }, forms, 'documents')).toBe(false);
  });
});

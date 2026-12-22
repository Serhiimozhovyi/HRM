import { buildFields, readFields } from '../requisition-content/requisition-content';

const base = {
  comment: '', description: ' Продаж зернових ', responsibilities: 'Пошук клієнтів\n\n  Ведення договорів ', requirements: 'Досвід від 2 років',
  conditions: ' Офіс у Києві ', vacancyType: 'permanent' as const, expectedReturnDate: '2027-01-01', reservationNeeded: false, jobInstruction: '', competencies: '',
  corporateCompetencies: '', custom: [],
};

describe('buildFields (БВ-1)', () => {
  it('текст і списки: описи обрізаються, обов\'язки й вимоги стають масивами рядків', () => {
    expect(buildFields(base)).toEqual({
      description: 'Продаж зернових', responsibilities: ['Пошук клієнтів', 'Ведення договорів'], requirements: ['Досвід від 2 років'],
      conditions: 'Офіс у Києві', vacancyType: 'permanent', reservationNeeded: false,
    });
  });

  it('для постійної вакансії дата повернення не надсилається, для інших типів — надсилається', () => {
    expect(buildFields(base)).not.toHaveProperty('expectedReturnDate');
    const maternity = buildFields({ ...base, vacancyType: 'maternity', reservationNeeded: true, comment: 'Терміново' });
    expect(maternity).toMatchObject({ vacancyType: 'maternity', expectedReturnDate: '2027-01-01', reservationNeeded: true, comment: 'Терміново' });
  });

  it('правка чернетки: форма відновлює збережене, а невідомі ключі не губляться', () => {
    const saved = { reason: 'Розширення', description: 'Опис', competencies: ['Планування', 'Аналіз'],
      custom: [{ label: 'Графік', value: '5/2', required: true }], vacancyType: 'permanent', reservationNeeded: true };
    expect(buildFields(readFields(saved), saved)).toEqual(saved);
    expect(buildFields({ ...readFields(saved), competencies: '' }, saved)).not.toHaveProperty('competencies');
  });

  it('додаткове поле без назви не зберігається', () => {
    expect(buildFields({ ...base, custom: [{ label: ' ', value: 'x', required: false }] })).not.toHaveProperty('custom');
  });
});

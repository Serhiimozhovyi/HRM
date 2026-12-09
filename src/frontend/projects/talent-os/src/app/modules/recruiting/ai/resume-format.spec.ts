import { fromText, isEmptyValue, sameValue, suggestedValue, toText } from './resume-format';

describe('resume-format', () => {
  it('структури → текст по рядку на пункт і назад', () => {
    const exp = [{ position: 'Бухгалтер', company: 'ТОВ Тест', years: '2019–2023', description: 'Облік' }];
    expect(toText('experience', exp)).toBe('Бухгалтер | ТОВ Тест | 2019–2023 | Облік');
    expect(fromText('experience', 'Бухгалтер | ТОВ Тест | 2019–2023 | Облік\n\n')).toEqual(exp);
    expect(fromText('languages', 'Англійська | B2')).toEqual([{ language: 'Англійська', level: 'B2' }]);
    expect(fromText('education', 'Університет | Облік | 2015–2019')).toEqual([{ institution: 'Університет', speciality: 'Облік', years: '2015–2019' }]);
  });

  it('списки, число й рядки', () => {
    expect(toText('skills', ['Excel', '1С'])).toBe('Excel\n1С');
    expect(fromText('skills', ' Excel \n\n1С ')).toEqual(['Excel', '1С']);
    expect(fromText('totalExperienceYears', '4,5')).toBe(4.5);
    expect(fromText('totalExperienceYears', '')).toBeNull();
    expect(fromText('city', ' Київ ')).toBe('Київ');
  });

  it('email пропозиції — перша адреса; порожні значення', () => {
    expect(suggestedValue('email', { emails: ['a@example.com', 'b@example.com'] })).toBe('a@example.com');
    expect(suggestedValue('email', {})).toBeNull();
    expect(isEmptyValue([])).toBe(true);
    expect(isEmptyValue('  ')).toBe(true);
    expect(isEmptyValue(0)).toBe(false);
  });

  it('конфлікт: порівняння без урахування регістру й пробілів', () => {
    expect(sameValue('city', 'Київ ', 'київ')).toBe(true);
    expect(sameValue('skills', ['A'], ['B'])).toBe(false);
  });
});

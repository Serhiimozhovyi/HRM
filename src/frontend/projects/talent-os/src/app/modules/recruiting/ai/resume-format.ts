import { EducationItem, ExperienceItem, LanguageItem, ResumeCurrentDto, ResumeParseResult } from 'api';

export type ResumeKey =
  | 'fullName' | 'email' | 'phones' | 'city'
  | 'summary' | 'totalExperienceYears' | 'skills' | 'languages' | 'experience' | 'education';

/** Ключі контактів і профілю збігаються з `ResumeFields` бекенду. */
export const CONTACT_KEYS: readonly ResumeKey[] = ['fullName', 'email', 'phones', 'city'];
export const PROFILE_KEYS: readonly ResumeKey[] = ['summary', 'totalExperienceYears', 'skills', 'languages', 'experience', 'education'];

const SEP = ' | ';
const lines = (text: string) => text.split('\n').map((l) => l.trim()).filter(Boolean);
const cols = (line: string, n: number) => {
  const parts = line.split('|').map((p) => p.trim());
  return Array.from({ length: n }, (_, i) => parts[i] ?? '');
};
const nonEmpty = <T extends object>(item: T) => Object.values(item).some((v) => typeof v === 'string' && v !== '');

/** Значення пропозиції AI для ключа (email — перша адреса). */
export function suggestedValue(key: ResumeKey, s: ResumeParseResult): unknown {
  switch (key) {
    case 'email': return s.emails?.[0] ?? null;
    case 'phones': return s.phones ?? [];
    case 'skills': return s.skills ?? [];
    case 'languages': return s.languages ?? [];
    case 'experience': return s.experience ?? [];
    case 'education': return s.education ?? [];
    default: return (s as Record<string, unknown>)[key] ?? null;
  }
}

/** Поточне значення з кандидата й профілю. */
export function currentValue(key: ResumeKey, c: ResumeCurrentDto): unknown {
  switch (key) {
    case 'fullName': return c.fullName;
    case 'email': return c.email;
    case 'phones': return c.phones;
    case 'city': return c.city;
    default: return (c.profile as unknown as Record<string, unknown>)[key] ?? null;
  }
}

export function isEmptyValue(v: unknown): boolean {
  if (v === null || v === undefined) return true;
  if (typeof v === 'string') return v.trim() === '';
  if (Array.isArray(v)) return v.length === 0;
  return false;
}

/** Текст для показу й редагування: список — по рядку на пункт, структури — поля через « | ». */
export function toText(key: ResumeKey, v: unknown): string {
  if (isEmptyValue(v)) return '';
  switch (key) {
    case 'phones': case 'skills': return (v as string[]).join('\n');
    case 'languages': return (v as LanguageItem[]).map((i) => [i.language, i.level].join(SEP)).join('\n');
    case 'experience': return (v as ExperienceItem[]).map((i) => [i.position, i.company, i.years, i.description].join(SEP)).join('\n');
    case 'education': return (v as EducationItem[]).map((i) => [i.institution, i.speciality, i.years].join(SEP)).join('\n');
    default: return String(v);
  }
}

/** Зворотне перетворення тексту, виправленого рекрутером, у значення для `apply`. */
export function fromText(key: ResumeKey, text: string): unknown {
  switch (key) {
    case 'phones': case 'skills': return lines(text);
    case 'languages': return lines(text).map((l) => { const [language, level] = cols(l, 2); return { language, level }; }).filter(nonEmpty);
    case 'experience':
      return lines(text).map((l) => { const [position, company, years, description] = cols(l, 4); return { position, company, years, description }; }).filter(nonEmpty);
    case 'education':
      return lines(text).map((l) => { const [institution, speciality, years] = cols(l, 3); return { institution, speciality, years }; }).filter(nonEmpty);
    case 'totalExperienceYears': { const n = Number(text.replace(',', '.')); return text.trim() === '' || Number.isNaN(n) ? null : n; }
    default: return text.trim();
  }
}

/** Поточне й запропоноване значення збігаються (немає конфлікту). */
export function sameValue(key: ResumeKey, a: unknown, b: unknown): boolean {
  return toText(key, a).trim().toLowerCase() === toText(key, b).trim().toLowerCase();
}

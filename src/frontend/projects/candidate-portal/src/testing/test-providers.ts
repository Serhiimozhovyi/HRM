import { Injectable } from '@angular/core';
import { provideTransloco, TranslocoLoader, Translation } from '@jsverse/transloco';
import { of } from 'rxjs';
import uk from '../../public/i18n/uk.json';

@Injectable()
class InlineLoader implements TranslocoLoader {
  getTranslation() {
    return of(uk as Translation);
  }
}

export function provideTestI18n() {
  return provideTransloco({
    config: { availableLangs: ['uk'], defaultLang: 'uk', reRenderOnLangChange: false, prodMode: true },
    loader: InlineLoader,
  });
}

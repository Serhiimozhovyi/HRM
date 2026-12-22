import { ApplicationConfig, isDevMode, provideAppInitializer, provideBrowserGlobalErrorListeners, inject, LOCALE_ID } from '@angular/core';
import { registerLocaleData } from '@angular/common';
import localeUk from '@angular/common/locales/uk';
import { provideHttpClient, withInterceptors, withNoXsrfProtection } from '@angular/common/http';
import { PreloadAllModules, RouteReuseStrategy, provideRouter, withComponentInputBinding, withPreloading } from '@angular/router';
import { provideTransloco, TranslocoService } from '@jsverse/transloco';
import { provideApiConfiguration } from 'api';
import { firstValueFrom } from 'rxjs';
import { routes } from './app.routes';
import { errorInterceptor } from './core/http/error.interceptor';
import { xsrfInterceptor } from './core/http/xsrf.interceptor';
import { RecordReuseStrategy } from './layout/route-reuse';
import { TranslocoHttpLoader } from './core/i18n/transloco-loader';

registerLocaleData(localeUk);

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    // решта сторінок дозавантажується у фоні: перехід між розділами без очікування коду
    provideRouter(routes, withComponentInputBinding(), withPreloading(PreloadAllModules)),
    { provide: RouteReuseStrategy, useClass: RecordReuseStrategy },
    // власний XSRF-інтерсептор під BFF (X-XSRF-TOKEN із cookie XSRF-TOKEN) замість вбудованого
    provideHttpClient(withNoXsrfProtection(), withInterceptors([xsrfInterceptor, errorInterceptor])),
    provideApiConfiguration(''), // той самий origin: dev-проксі або BFF у проді
    { provide: LOCALE_ID, useValue: 'uk' },
    provideTransloco({
      config: { availableLangs: ['uk'], defaultLang: 'uk', reRenderOnLangChange: false, prodMode: !isDevMode() },
      loader: TranslocoHttpLoader,
    }),
    // переклади потрібні ще до першого рендеру (меню, заголовки колонок)
    provideAppInitializer(() => firstValueFrom(inject(TranslocoService).load('uk'))),
  ],
};

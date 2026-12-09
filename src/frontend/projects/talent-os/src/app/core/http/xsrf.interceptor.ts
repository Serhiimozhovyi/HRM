import { HttpInterceptorFn } from '@angular/common/http';
import { DOCUMENT } from '@angular/common';
import { inject } from '@angular/core';

const SAFE_METHODS = new Set(['GET', 'HEAD', 'OPTIONS']);

function readCookie(cookies: string, name: string): string | null {
  for (const part of cookies.split(';')) {
    const [k, ...v] = part.trim().split('=');
    if (k === name) return decodeURIComponent(v.join('='));
  }
  return null;
}

/** BFF: cookie-сесія (withCredentials) + X-XSRF-TOKEN із cookie XSRF-TOKEN на небезпечних методах. */
export const xsrfInterceptor: HttpInterceptorFn = (req, next) => {
  const cookies = inject(DOCUMENT).cookie;
  let clone = req.clone({ withCredentials: true });
  if (!SAFE_METHODS.has(req.method.toUpperCase())) {
    const token = readCookie(cookies, 'XSRF-TOKEN');
    if (token) clone = clone.clone({ setHeaders: { 'X-XSRF-TOKEN': token } });
  }
  return next(clone);
};

import { Component, inject } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, RouteReuseStrategy, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { RecordReuseStrategy } from './route-reuse';

@Component({ template: '{{ id }}' })
class Card { readonly id = inject(ActivatedRoute).snapshot.params['id'] as string; }

describe('RecordReuseStrategy', () => {
  async function open() {
    TestBed.configureTestingModule({ providers: [
      provideRouter([{ path: 'a/:id', component: Card }, { path: 'keep/:id', component: Card, data: { keepOnParams: true } }]),
      { provide: RouteReuseStrategy, useClass: RecordReuseStrategy },
    ] });
    return RouterTestingHarness.create();
  }

  it('інша картка — нова сторінка; зміна фільтрів сторінку не перестворює', async () => {
    const h = await open();
    const one = await h.navigateByUrl('/a/1', Card);
    expect(await h.navigateByUrl('/a/1?tab=x', Card)).toBe(one);
    const two = await h.navigateByUrl('/a/2', Card);
    expect(two).not.toBe(one);
    expect(two.id).toBe('2');
  });

  it('keepOnParams лишає ту саму сторінку', async () => {
    const h = await open();
    const one = await h.navigateByUrl('/keep/1', Card);
    expect(await h.navigateByUrl('/keep/2', Card)).toBe(one);
  });
});

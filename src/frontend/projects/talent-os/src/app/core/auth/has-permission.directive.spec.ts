import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideFakeAuth } from '../../../testing/test-providers';
import { HasPermissionDirective } from './has-permission.directive';

@Component({
  imports: [HasPermissionDirective],
  template: `
    <button id="yes" *hasPermission="'recruiting.requisition.approve'">ok</button>
    <button id="no" *hasPermission="'recruiting.requisition.delete'">no</button>
  `,
})
class Host {}

describe('HasPermissionDirective', () => {
  it('рендерить елемент лише за наявності дозволу', async () => {
    TestBed.configureTestingModule({ providers: [provideFakeAuth(['recruiting.requisition.approve'])] });
    const fixture = TestBed.createComponent(Host);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector('#yes')).not.toBeNull();
    expect(el.querySelector('#no')).toBeNull();
  });
});

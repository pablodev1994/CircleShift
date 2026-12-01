import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { MemberProfile } from './member-profile';

describe('MemberProfile', () => {
  let fixture: ComponentFixture<MemberProfile>;
  let http: HttpTestingController;
  let el: HTMLElement;

  const ana = {
    id: 'm2',
    displayName: 'Ana',
    timeZoneId: 'America/Bogota',
    bio: null,
    languages: ['es'],
    areaLabel: null,
  };

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  async function render(profile: object | null): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [MemberProfile],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    fixture = TestBed.createComponent(MemberProfile);
    fixture.componentRef.setInput('id', 'm2');
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne('/api/v1/auth/me').flush({ id: 'm1', displayName: 'Bruno', roles: [], permissions: [] });
    await settle();
    const request = http.expectOne('/api/v1/members/m2');
    if (profile) {
      request.flush(profile);
    } else {
      request.flush({ code: 'profile.not_found' }, { status: 404, statusText: 'Not Found' });
    }
    await settle();
  }

  function button(name: string): HTMLButtonElement | undefined {
    return Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === name);
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('shows the same page for hidden, blocked and missing profiles', async () => {
    await render(null);
    expect(el.querySelector('h1')?.textContent).toContain('Profile not available');
    expect(el.textContent).toContain('does not exist or is not visible to you');
  });

  it('moves focus to Cancel when the block confirmation opens, and back on Escape', async () => {
    await render(ana);

    button('Block Ana')?.click();
    await settle();
    expect(document.activeElement).toBe(button('Cancel') as HTMLElement);
    expect(button('Yes, block Ana')).toBeDefined();

    (document.activeElement as HTMLElement).dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await settle();
    expect(button('Yes, block Ana')).toBeUndefined();
    expect(document.activeElement).toBe(button('Block Ana') as HTMLElement);
  });
});

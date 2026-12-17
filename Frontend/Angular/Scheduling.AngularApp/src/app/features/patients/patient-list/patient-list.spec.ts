import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { PatientApi } from '@core/services/patient-api';
import { badRequest } from '@core/testing/http-errors';
import { PatientList } from './patient-list';

describe('PatientList', () => {
  const patients = [
    { id: 'p1', firstName: 'Leon', lastName: 'Bracke', email: 'leon@test.com', dateOfBirth: '2020-01-01', status: 'Active' },
    { id: 'p2', firstName: 'Liv', lastName: 'Bracke', email: 'liv@test.com', dateOfBirth: '2021-01-01', status: 'Suspended' },
  ];
  let api: { getAll: ReturnType<typeof vi.fn> };

  async function create() {
    const fixture = TestBed.createComponent(PatientList);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement, cmp: fixture.componentInstance as unknown as { filter(s: string): void } };
  }

  beforeEach(() => {
    api = { getAll: vi.fn(() => of(patients)) };
    TestBed.configureTestingModule({
      imports: [PatientList],
      providers: [provideZonelessChangeDetection(), provideRouter([]), { provide: PatientApi, useValue: api }],
    });
  });

  it('lists the patients with their status', async () => {
    const { el } = await create();
    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(el.textContent).toContain('leon@test.com');
    expect(Array.from(el.querySelectorAll('p-tag')).map((t) => t.textContent?.trim())).toEqual(['Active', 'Suspended']);
  });

  it('loads again with the chosen status, and without a filter for All', async () => {
    const { cmp } = await create();
    expect(api.getAll).toHaveBeenLastCalledWith({ status: undefined });
    cmp.filter('Suspended');
    expect(api.getAll).toHaveBeenLastCalledWith({ status: 'Suspended' });
    cmp.filter('');
    expect(api.getAll).toHaveBeenLastCalledWith({ status: undefined });
  });

  it('shows the API error instead of failing silently', async () => {
    api.getAll.mockReturnValue(badRequest('ERR_SOMETHING'));
    const { el } = await create();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('English message');
  });
});

import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '@env/environment';
import { PatientApi } from './patient-api';

describe('PatientApi', () => {
  const base = `${environment.schedulingApiUrl}/api/patients`;
  let api: PatientApi;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(PatientApi);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('filters the list by status', () => {
    api.getAll({ status: 'Suspended' }).subscribe();
    expect(http.expectOne(`${base}?status=Suspended`).request.method).toBe('GET');
  });

  it('deletes by id', () => {
    api.delete('p1').subscribe();
    expect(http.expectOne(`${base}/p1`).request.method).toBe('DELETE');
  });
});

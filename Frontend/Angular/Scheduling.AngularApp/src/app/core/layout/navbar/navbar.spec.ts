import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '@core/services/auth';
import { Navbar } from './navbar';

describe('Navbar', () => {
  const user = signal<{ name: string } | null>(null);
  const auth = {
    user,
    isAuthenticated: () => user() !== null,
    isLoading: signal(false),
    login: vi.fn(),
    logout: vi.fn(),
  };

  async function create() {
    TestBed.configureTestingModule({
      imports: [Navbar],
      providers: [provideZonelessChangeDetection(), provideRouter([]), { provide: AuthService, useValue: auth }],
    });
    const fixture = TestBed.createComponent(Navbar);
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  beforeEach(() => user.set(null));

  it('offers login when nobody is logged in', async () => {
    const el = await create();
    expect(el.textContent).toContain('Login');
    expect(el.textContent).not.toContain('Patients');
  });

  it('shows the patients link and the user name when logged in', async () => {
    user.set({ name: 'admin@test.com' });
    const el = await create();
    expect(el.textContent).toContain('Patients');
    expect(el.textContent).toContain('admin@test.com');
  });
});

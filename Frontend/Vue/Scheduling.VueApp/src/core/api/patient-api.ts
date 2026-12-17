import type { SuccessOrFailureResponse } from "@/shared/models/success-or-failure-response";
import type { CreatePatientRequest, CreatePatientResponse, Patient, PatientFilterParams } from "@core/models/patient";

const apiUrl = import.meta.env.VITE_SCHEDULING_API_URL;
const baseUrl = `${apiUrl}/api/patients`;

// Same contract as the Angular auth interceptor: send the auth cookie cross-origin, and mark the call
// as AJAX so the API answers 401 instead of redirecting to IdentityServer. On 401, start the login flow.
async function apiFetch(url: string, init: RequestInit = {}): Promise<Response> {
    const headers = new Headers(init.headers);
    headers.set('X-Requested-With', 'XMLHttpRequest');

    const response = await fetch(url, { ...init, headers, credentials: 'include' });
    if (response.status === 401) {
        window.location.href = `${apiUrl}/auth/login?returnUrl=${encodeURIComponent(window.location.href)}`;
        // Never settles (like the Angular interceptor's EMPTY): no error toast or query retry while the page navigates away.
        return new Promise<Response>(() => {});
    }

    return response;
}

async function json<T>(response: Response): Promise<T> {
    if(!response.ok){
        throw new Error(`Request failed: ${response.status} ${response.statusText}`);
    }

    return response.json() as Promise<T>;
}

export const patientApi = {
    getAll(params?: PatientFilterParams): Promise<Patient[]> {
        const query = params?.status ? `?status=${encodeURIComponent(params.status)}` : '';
        return apiFetch(`${baseUrl}/${query}`).then(json<Patient[]>);
    },

    getById(id: string): Promise<Patient> {
        return apiFetch(`${baseUrl}/${id}`).then(json<Patient>);
    },

    create(request: CreatePatientRequest): Promise<CreatePatientResponse> {
        return apiFetch(baseUrl, {
            method: 'POST',
            headers: {'Content-Type': 'application/json' },
            body: JSON.stringify(request),
        }).then(json<CreatePatientResponse>);
    },

    suspend(id: string): Promise<SuccessOrFailureResponse> {
        return apiFetch(`${baseUrl}/${id}/suspend`, {
            method: 'POST'
        }).then(json<SuccessOrFailureResponse>)
    },

    activate(id: string): Promise<SuccessOrFailureResponse> {
        return apiFetch(`${baseUrl}/${id}/activate`, {
            method: 'POST'
        }).then(json<SuccessOrFailureResponse>)
    },

    delete(id: string): Promise<SuccessOrFailureResponse> {
        return apiFetch(`${baseUrl}/${id}`, {
            method: 'DELETE'
        }).then(json<SuccessOrFailureResponse>)
    }
}
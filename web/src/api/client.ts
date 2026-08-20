const BASE_URL = "http://localhost:5203";

export function getToken(): string | null {
  return localStorage.getItem("hera_token");
}

export function setToken(token: string) {
  localStorage.setItem("hera_token", token);
}

export function clearToken() {
  localStorage.removeItem("hera_token");
}

class ApiError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

interface RequestOptions extends RequestInit {
  /**
   * The `modified_at` of the record as it was read. Sent as If-Match so the server can
   * refuse the write if someone else changed the record in the meantime.
   */
  ifMatch?: string | null;
}

async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const token = getToken();
  const headers: Record<string, string> = {
    "Content-Type": "application/json",
    ...(options.headers as Record<string, string> | undefined),
  };
  if (token) {
    headers["Authorization"] = `Bearer ${token}`;
  }

  if (options.ifMatch) {
    headers["If-Match"] = options.ifMatch;
  }

  const res = await fetch(`${BASE_URL}${path}`, { ...options, headers });

  if (!res.ok) {
    let message = res.statusText;
    try {
      const body = await res.json();
      message = body.error ?? message;
    } catch {
      // ignore parse failure
    }
    throw new ApiError(res.status, message);
  }

  if (res.status === 204) {
    return undefined as T;
  }
  return res.json() as Promise<T>;
}

export const api = {
  get: <T>(path: string) => request<T>(path, { method: "GET" }),
  post: <T>(path: string, body: unknown) =>
    request<T>(path, { method: "POST", body: JSON.stringify(body) }),
  // Updates require the record version that was read; the server rejects a PATCH without it.
  patch: <T>(path: string, body: unknown, ifMatch?: string | null) =>
    request<T>(path, { method: "PATCH", body: JSON.stringify(body), ifMatch }),
  delete: <T>(path: string) => request<T>(path, { method: "DELETE" }),
};

export { ApiError };

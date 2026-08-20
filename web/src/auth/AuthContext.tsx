import { createContext, useContext, useState, type ReactNode } from "react";
import { api, getToken, setToken, clearToken } from "../api/client";

interface User {
  id: string;
  email: string;
}

interface LoginResponse {
  token: string;
  user: User;
}

interface AuthContextValue {
  user: User | null;
  isAuthenticated: boolean;
  login: (email: string, password: string) => Promise<void>;
  logout: () => void;
}

const AuthContext = createContext<AuthContextValue | undefined>(undefined);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<User | null>(() => {
    const stored = localStorage.getItem("hera_user");
    return stored ? (JSON.parse(stored) as User) : null;
  });

  async function login(email: string, password: string) {
    const response = await api.post<LoginResponse>("/auth/login", { email, password });
    setToken(response.token);
    localStorage.setItem("hera_user", JSON.stringify(response.user));
    setUser(response.user);
  }

  function logout() {
    clearToken();
    localStorage.removeItem("hera_user");
    setUser(null);
  }

  return (
    <AuthContext.Provider value={{ user, isAuthenticated: !!getToken(), login, logout }}>
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error("useAuth must be used within AuthProvider");
  return ctx;
}

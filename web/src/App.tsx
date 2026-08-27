import { useEffect, useState } from "react";
import { Navigate, NavLink, Route, Routes, useLocation, useNavigate, useParams } from "react-router-dom";
import { AuthProvider, useAuth } from "./auth/AuthContext";
import { api } from "./api/client";
import { LoginPage } from "./pages/LoginPage";
import { EntityListPage } from "./admin/EntityListPage";
import { EntityEditorPage } from "./admin/EntityEditorPage";
import { PermissionsPage } from "./admin/PermissionsPage";
import { AccountingArea } from "./accounting/AccountingPages";
import type { Capabilities } from "./admin/types";
import { ListView } from "./components/ListView";
import { FormRenderer } from "./components/FormRenderer";
import { ErrorBoundary } from "./components/ErrorBoundary";
import "./App.css";

function RequireAuth({ children }: { children: React.ReactElement }) {
  const { isAuthenticated } = useAuth();
  if (!isAuthenticated) return <Navigate to="/login" replace />;
  return children;
}

interface EntityListing {
  entities: { name: string; label: string }[];
}

/**
 * Navigation built from the entity metadata rather than a hardcoded list, so defining a
 * new entity makes it reachable without touching the frontend.
 */
function EntityNav() {
  const { isAuthenticated } = useAuth();
  const [entities, setEntities] = useState<{ name: string; label: string }[]>([]);
  const [canAdminister, setCanAdminister] = useState(false);

  useEffect(() => {
    if (!isAuthenticated) {
      setEntities([]);
      setCanAdminister(false);
      return;
    }

    let cancelled = false;

    api
      .get<EntityListing>("/Metadata/entities")
      .then((res) => {
        if (!cancelled) setEntities(res.entities);
      })
      // Navigation is not worth failing the page over.
      .catch(() => undefined);

    // Whether to offer the admin area comes from the server rather than a hardcoded role
    // name, so the link cannot drift from what the permission model actually allows.
    api
      .get<Capabilities>("/api/admin/me")
      .then((res) => {
        if (!cancelled) setCanAdminister(res.canAdminister);
      })
      .catch(() => undefined);

    return () => {
      cancelled = true;
    };
  }, [isAuthenticated]);

  // Nothing in the nav is reachable while signed out, and offering links that all bounce
  // back to the login page is worse than offering none.
  if (!isAuthenticated) return null;

  return (
    <nav className="entity-nav">
      {entities.map((entity) => (
        <NavLink
          key={entity.name}
          to={`/${entity.name}`}
          className={({ isActive }) => (isActive ? "active" : undefined)}
        >
          {entity.label}
        </NavLink>
      ))}

      <NavLink
        to="/accounting/chart"
        className={({ isActive }) => (isActive ? "active" : undefined)}
      >
        Accounting
      </NavLink>

      {canAdminister && (
        <NavLink
          to="/admin/entities"
          className={({ isActive }) => (isActive ? "active admin-link" : "admin-link")}
        >
          Admin
        </NavLink>
      )}
    </nav>
  );
}

function TopBar() {
  const { user, logout } = useAuth();
  const navigate = useNavigate();

  function handleLogout() {
    logout();
    navigate("/login");
  }

  return (
    <header className="top-bar">
      <div className="top-bar-left">
        <span className="brand">Hera</span>
        <EntityNav />
      </div>
      {user && (
        <span className="user-info">
          {user.email}
          <button onClick={handleLogout}>Logout</button>
        </span>
      )}
    </header>
  );
}

function ListRoute() {
  const { entity } = useParams<{ entity: string }>();
  if (!entity) return null;
  return <ListView entity={entity} />;
}

function NewRoute() {
  const { entity } = useParams<{ entity: string }>();
  if (!entity) return null;
  return <FormRenderer entity={entity} />;
}

function EditRoute() {
  const { entity, id } = useParams<{ entity: string; id: string }>();
  if (!entity || !id) return null;
  return <FormRenderer entity={entity} recordId={id} />;
}

function AppShell() {
  const location = useLocation();

  return (
    <div className="app-shell">
      <TopBar />
      <main className="app-main">
        <ErrorBoundary resetKey={location.pathname}>
          <Routes>
            <Route path="/login" element={<LoginPage />} />

            {/* Declared before /:entity, which would otherwise capture "admin". */}
            <Route
              path="/admin/entities"
              element={
                <RequireAuth>
                  <EntityListPage />
                </RequireAuth>
              }
            />
            <Route
              path="/admin/entities/:entity"
              element={
                <RequireAuth>
                  <EntityEditorPage />
                </RequireAuth>
              }
            />
            <Route
              path="/admin/permissions"
              element={
                <RequireAuth>
                  <PermissionsPage />
                </RequireAuth>
              }
            />
            <Route
              path="/accounting/*"
              element={
                <RequireAuth>
                  <AccountingArea />
                </RequireAuth>
              }
            />
            <Route
              path="/:entity"
              element={
                <RequireAuth>
                  <ListRoute />
                </RequireAuth>
              }
            />
            <Route
              path="/:entity/new"
              element={
                <RequireAuth>
                  <NewRoute />
                </RequireAuth>
              }
            />
            <Route
              path="/:entity/:id"
              element={
                <RequireAuth>
                  <EditRoute />
                </RequireAuth>
              }
            />
            <Route path="/" element={<Navigate to="/contact" replace />} />
          </Routes>
        </ErrorBoundary>
      </main>
    </div>
  );
}

export default function App() {
  return (
    <AuthProvider>
      <AppShell />
    </AuthProvider>
  );
}

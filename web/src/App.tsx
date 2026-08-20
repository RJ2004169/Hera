import { useEffect, useState } from "react";
import { Navigate, NavLink, Route, Routes, useNavigate, useParams } from "react-router-dom";
import { AuthProvider, useAuth } from "./auth/AuthContext";
import { api } from "./api/client";
import { LoginPage } from "./pages/LoginPage";
import { ListView } from "./components/ListView";
import { FormRenderer } from "./components/FormRenderer";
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

  useEffect(() => {
    if (!isAuthenticated) {
      setEntities([]);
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

    return () => {
      cancelled = true;
    };
  }, [isAuthenticated]);

  if (entities.length === 0) return null;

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
  return (
    <div className="app-shell">
      <TopBar />
      <main className="app-main">
        <Routes>
          <Route path="/login" element={<LoginPage />} />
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

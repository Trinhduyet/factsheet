import React from "react";
import ReactDOM from "react-dom/client";
import { BrowserRouter } from "react-router-dom";
import App from "./App";
import { ManagementSession } from "./ManagementSession";
import "./index.css";

ReactDOM.createRoot(document.getElementById("root")!).render(
  <React.StrictMode>
    <BrowserRouter>
      <ManagementSession>{(user, signOut) => <App user={user} signOut={signOut} />}</ManagementSession>
    </BrowserRouter>
  </React.StrictMode>,
);

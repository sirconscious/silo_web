# silo_web

Web stack for [Silo](https://github.com/sirconscious/Silo-2), a tiny container engine.

- [`Silo.Api`](Silo.Api/README.md): ASP.NET Core API (containers, groups, roles, logs, reports), Postgres.
- [`silo_fronted`](silo_fronted/README.md): Next.js + shadcn/ui web interface.
- [`silo_Agent`](silo_Agent/README.md): AI assistant (FastAPI + LangGraph + OpenAI) that manages a
  group's containers in natural language, acting as the logged-in user.

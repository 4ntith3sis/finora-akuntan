# Security review — Phase 11 QA

## Scope and evidence

This is a repository-level review, not a penetration test or production security certification.
The Phase 11 QA pass inspected ASP.NET Core startup/authentication configuration, endpoint policies,
CSRF filters, cookie settings, rate limiting, CORS configuration, role checks, database access
patterns, test coverage, and package advisories. Existing authorization and CSRF HTTP tests are part
of the integration suite.

## Controls observed

- ASP.NET Identity handles authentication and password storage; no application-defined plaintext
  password storage was identified in the reviewed implementation.
- Authentication cookies are HttpOnly and SameSite Strict; Secure is Always outside Development.
- The CSRF cookie is intentionally readable by the client and uses SameSite Strict; unsafe endpoint
  groups use the CSRF endpoint filter.
- Endpoint authorization policies and role checks are enforced on the server. Viewer mutation
  rejection, anonymous access, and selected administrator/accountant flows are covered by tests.
- Login has a configured rate-limit policy. CORS uses configured allowed origins with credentials.
- EF Core parameterized queries are used for normal data access; raw SQL occurrences reviewed are
  fixed/parameterized or migration/fixture SQL.
- Audit actions are written through the existing audit service; append-only behavior has existing
  test coverage, but Phase 11 did not add a tamper/penetration test.
- `dotnet list Finora.sln package --vulnerable --include-transitive`: no vulnerable NuGet packages.
- `npm audit`: zero vulnerabilities after updating a vulnerable transitive `minimatch` patch in
  `package-lock.json` (11.0.9 → 11.0.12). Production-only npm audit also reported zero.

## Limitations

- No external penetration test, fuzzing campaign, or exhaustive IDOR/XSS assessment was run.
- No production deployment or production configuration was examined. Development cookie behavior is
  intentionally different and must not be treated as a production setting.
- Secret scanning of all historical Git objects was not possible: this workspace has no commits and
  all project files are untracked. Current local `.env` files were not included in this document.
- Authorization and CSRF tests cover selected workflows, not every endpoint/role combination.

Do not treat this review as operational/security sign-off for production use.

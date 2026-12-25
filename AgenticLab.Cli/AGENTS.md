# Project Rules & Architecture Guidelines

## Stack & Conventions
- .NET Web API project using Clean Architecture.
- Prefer built-in abstractions (`IMemoryCache`, `IDistributedCache`) over custom cache wrappers or background cleanup tasks.
- Prefer the Decorator pattern or keeping caching inside the Infrastructure layer (`Infrastructure/Repositories/`).

## Output Expectations
- Only reference exact relative file paths that appear in `<repository_ast_outline>`.
- Keep plans minimal: maximum 4-5 concise steps.
- Rate risk accurately: adding an in-memory cache to a single repository is typically `Low` or `Medium`, not `High`.
- Never invent unnecessary background services for standard `IMemoryCache` usage (use `AbsoluteExpirationRelativeToNow` / `SlidingExpiration` instead).
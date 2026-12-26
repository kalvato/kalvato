# Contributing to Kalvato

Thank you for helping. Small fixes can go straight into a pull request. For anything larger, please open an issue or a discussion first, so that nobody writes code that does not fit.

## A good report

Say which version of Kalvato, .NET and the database you use, and whether you use EF Core or SQL. The shortest resource that shows the problem helps most.

## Build from source

You need the .NET 11 SDK and Node.js 22.12 or newer. To run the tests on every supported version, you also need the ASP.NET Core runtimes for .NET 8, 9 and 10.

```
cd ui
npm ci
npm run build
cd ..
dotnet build
dotnet test
```

The database tests need PostgreSQL, SQL Server and MySQL. Put the connection strings in `KALVATO_TEST_POSTGRES`, `KALVATO_TEST_SQLSERVER` and `KALVATO_TEST_MYSQL`. `KALVATO_TEST_ORACLE` and `KALVATO_TEST_MONGO` do the same for Oracle and MongoDB. SQLite needs nothing. Tests for a database without a connection string are skipped. The tests create and delete their own databases, with names that start with `kalvato_`. GitHub runs them on every supported database.

The browser tests need a running sample. `KALVATO_BROWSER` names an installed browser, such as `msedge` or `chrome`:

```
cd ui
KALVATO_BROWSER=chrome npm run e2e
```

Start a database for the sample with `docker compose up -d`. Then start the sample and open http://localhost:5080/admin:

```
dotnet run --project samples/Kalvato.Sample.Shop
```

With `--Demo=true`, the sample becomes a public demo: every visitor gets a shop with its own database and files, and it is deleted when nobody uses it. [Demo.cs](https://github.com/kalvato/kalvato/blob/main/samples/Kalvato.Sample.Shop/Demo.cs) needs PostgreSQL, and a user who may create databases.

## Before you open a pull request

- Add a test that fails without your change.
- Run `dotnet format` and, in the folder `ui`, `npm run build` and `npm run texts -- --check`.
- Texts that people see are written in English in the code. Put the same text into every file in `translations`.
- Keep the public API small. A test compares it with a list, and tells you how to update that list.

## Translations

The files in `translations` hold the English text on the left and the translation on the right. If something sounds wrong in your language, please correct it. Most translations have not been read by a native speaker yet.

## License

Your contribution is published under the [MIT license](LICENSE) of Kalvato.

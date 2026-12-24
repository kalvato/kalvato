# Kalvato

An open-source admin panel and business-app framework for ASP.NET Core.

Kalvato is in early development. There is no public release yet, and the API will change.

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

Start the sample and open http://localhost:5080/admin:

```
dotnet run --project samples/Kalvato.Sample.Shop
```

## License

MIT

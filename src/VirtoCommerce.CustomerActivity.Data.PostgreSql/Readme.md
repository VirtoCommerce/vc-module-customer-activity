## Package manager
```
Add-Migration Initial -Context VirtoCommerce.CustomerActivity.Data.Repositories.CustomerActivityDbContext -Project VirtoCommerce.CustomerActivity.Data.PostgreSql -StartupProject VirtoCommerce.CustomerActivity.Data.PostgreSql -OutputDir Migrations -Verbose -Debug
```

### Entity Framework Core Commands
```
dotnet tool install --global dotnet-ef --version 10.0.16
```

**Generate Migrations**
```
dotnet ef migrations add Initial
dotnet ef migrations add Update1
dotnet ef migrations add Update2
```
etc..

**Apply Migrations**
```
dotnet ef database update -- "{connection string}"
```

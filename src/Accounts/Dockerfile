FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY src/Common/Common.csproj src/Common/
COPY src/Accounts/Accounts.csproj src/Accounts/
RUN dotnet restore src/Accounts/Accounts.csproj
COPY src/Common/ src/Common/
COPY src/Accounts/ src/Accounts/
RUN dotnet publish src/Accounts/Accounts.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Accounts.dll"]

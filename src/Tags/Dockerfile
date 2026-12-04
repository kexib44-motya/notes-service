FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY src/Common/Common.csproj src/Common/
COPY src/Tags/Tags.csproj src/Tags/
RUN dotnet restore src/Tags/Tags.csproj
COPY src/Common/ src/Common/
COPY src/Tags/ src/Tags/
RUN dotnet publish src/Tags/Tags.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Tags.dll"]

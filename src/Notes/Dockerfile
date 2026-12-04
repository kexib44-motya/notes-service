FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY src/Common/Common.csproj src/Common/
COPY src/Notes/Notes.csproj src/Notes/
RUN dotnet restore src/Notes/Notes.csproj
COPY src/Common/ src/Common/
COPY src/Notes/ src/Notes/
RUN dotnet publish src/Notes/Notes.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Notes.dll"]

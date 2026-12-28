# ASP.NET Core backend (Django had no Dockerfile — it used nixpacks/Procfile).
# This is provided as a convenience for side-by-side runs and deployment.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/ChatRoom.Api/ChatRoom.Api.csproj src/ChatRoom.Api/
RUN dotnet restore src/ChatRoom.Api/ChatRoom.Api.csproj
COPY src/ src/
RUN dotnet publish src/ChatRoom.Api/ChatRoom.Api.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
# Run as the built-in non-root user provided by the .NET runtime image.
USER app
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 CMD curl -f http://localhost:8080/health/live || exit 1
ENTRYPOINT ["dotnet", "ChatRoom.Api.dll"]
# --- build stage ---
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY src/RtcServer/*.csproj src/RtcServer/
RUN dotnet restore src/RtcServer/RtcServer.csproj

COPY . .
RUN dotnet publish src/RtcServer/RtcServer.csproj -c Release -o /app/publish

# --- runtime stage ---
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app

USER app

COPY --from=build /app/publish .

EXPOSE 8080
EXPOSE 8443

ENTRYPOINT ["dotnet", "RtcServer.dll"]

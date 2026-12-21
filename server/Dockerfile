# Build
FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY PosApi.csproj .
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release --no-restore -o /out

# Run
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /out .
# The signing key lives in /keys (a named volume in docker-compose.yml), owned by the non-root app user.
RUN mkdir /keys && chown $APP_UID /keys
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8081
EXPOSE 8081
ENTRYPOINT ["dotnet", "PosApi.dll"]

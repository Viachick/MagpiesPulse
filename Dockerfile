ARG REGISTRY=mcr.microsoft
FROM ${REGISTRY}.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["MagpiesPulse.csproj", "./"]
RUN dotnet restore "MagpiesPulse.csproj"
COPY . .
RUN dotnet publish "MagpiesPulse.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM ${REGISTRY}.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "MagpiesPulse.dll"]

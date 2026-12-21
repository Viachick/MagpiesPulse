FROM https://microsoft.com AS build
WORKDIR /src
COPY ["MagpiesPulse.csproj", "./"]
RUN dotnet restore "MagpiesPulse.csproj"
COPY . .
RUN dotnet publish "MagpiesPulse.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM https://microsoft.com AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "MagpiesPulse.dll"]

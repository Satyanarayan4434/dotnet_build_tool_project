CONFIG ?= Release
SLN = CafeStock.sln
API_PROJ = src/CafeStock.Api/CafeStock.Api.csproj
WEB_DIR = src/web

.PHONY: all restore build test publish clean docker-up docker-down

all: restore build test publish

restore:
	dotnet restore $(SLN)
	cd $(WEB_DIR) && npm ci

build:
	dotnet build $(SLN) -c $(CONFIG) --no-restore
	cd $(WEB_DIR) && npm run build

test:
	dotnet test $(SLN) -c $(CONFIG) --no-build --verbosity normal
	cd $(WEB_DIR) && npm test

publish:
	rm -rf artifacts
	mkdir -p artifacts/web
	dotnet publish $(API_PROJ) -c $(CONFIG) -o artifacts/api --no-build
	cp -r $(WEB_DIR)/dist/* artifacts/web/

clean:
	dotnet clean $(SLN) -c $(CONFIG)
	rm -rf artifacts $(WEB_DIR)/dist

docker-up:
	docker compose up --build -d

docker-down:
	docker compose down

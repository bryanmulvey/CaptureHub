#!/usr/bin/env python3
"""Contract validation beyond scripts/validate-spec.py (spec 06 'Contract governance').

- OpenAPI 3.1 is validated with a full 3.1-aware validator (not just JSON Schema syntax).
- Every MCP tool input/output schema is a valid JSON Schema 2020-12 document whose local $refs resolve.
- Every MCP tool maps to an OpenAPI operation with identical required scopes.
- Both export archive schemas are valid 2020-12 schemas.
Run: python scripts/validate-contracts.py
"""
import json
import sys
from pathlib import Path

import yaml
from jsonschema import Draft202012Validator
from openapi_spec_validator import OpenAPIV31SpecValidator, validate

ROOT = Path(__file__).resolve().parents[1]
errors: list[str] = []


def check(condition: bool, message: str) -> None:
    if not condition:
        errors.append(message)


def local_refs(node, schema_root, where: str) -> None:
    """Every '#/...' $ref inside a standalone schema must resolve inside that schema."""
    if isinstance(node, dict):
        ref = node.get("$ref")
        if isinstance(ref, str):
            check(ref.startswith("#"), f"{where}: non-local $ref {ref}")
            if ref.startswith("#/"):
                target = schema_root
                try:
                    for part in ref[2:].split("/"):
                        target = target[part.replace("~1", "/").replace("~0", "~")]
                except (KeyError, TypeError):
                    errors.append(f"{where}: unresolved $ref {ref}")
        for value in node.values():
            local_refs(value, schema_root, where)
    elif isinstance(node, list):
        for value in node:
            local_refs(value, schema_root, where)


# --- OpenAPI 3.1 -----------------------------------------------------------------------------
spec = yaml.safe_load((ROOT / "contracts/openapi.yaml").read_text())
check(spec.get("openapi", "").startswith("3.1"), "openapi.yaml must declare OpenAPI 3.1.x")
try:
    validate(spec, cls=OpenAPIV31SpecValidator)
except Exception as exc:
    errors.append(f"OpenAPI 3.1 validation failed: {type(exc).__name__}: {str(exc)[:500]}")

operations = {}
for path, item in spec["paths"].items():
    for method, op in item.items():
        if method in {"get", "post", "put", "patch", "delete"}:
            operations[op["operationId"]] = (method.upper(), path, op)

# --- MCP catalog -----------------------------------------------------------------------------
catalog = json.loads((ROOT / "contracts/mcp-tools.json").read_text())
check(catalog.get("endpoint") == "/mcp", "MCP endpoint must be /mcp")
names = [t["name"] for t in catalog["tools"]]
check(len(names) == len(set(names)), "duplicate MCP tool names")
for tool in catalog["tools"]:
    name = tool["name"]
    check(name == name.lower() and " " not in name, f"{name}: tool names must be snake_case")
    for key in ("inputSchema", "outputSchema"):
        schema = tool[key]
        try:
            Draft202012Validator.check_schema(schema)
        except Exception as exc:
            errors.append(f"{name}.{key}: invalid JSON Schema 2020-12: {str(exc)[:200]}")
        check(schema.get("type") == "object", f"{name}.{key}: must be an object schema")
        local_refs(schema, schema, f"{name}.{key}")
    op = operations.get(tool["x-rest-operation"])
    check(op is not None, f"{name}: unknown REST operation {tool['x-rest-operation']}")
    if op:
        check(
            sorted(tool["x-required-scopes"]) == sorted(op[2].get("x-required-scopes", [])),
            f"{name}: scopes differ from REST operation {tool['x-rest-operation']}",
        )
    ann = tool.get("annotations", {})
    check(all(k in ann for k in ("readOnlyHint", "destructiveHint", "idempotentHint", "openWorldHint")), f"{name}: incomplete annotations")
    check(ann.get("openWorldHint") is False, f"{name}: tools must be closed-world")

# --- Export archive schemas ------------------------------------------------------------------
for name in ("export-manifest.schema.json", "export-records.schema.json"):
    schema = json.loads((ROOT / "contracts" / name).read_text())
    try:
        Draft202012Validator.check_schema(schema)
    except Exception as exc:
        errors.append(f"{name}: {str(exc)[:200]}")
    local_refs(schema, schema, name)

if errors:
    print("CONTRACT VALIDATION FAILED", file=sys.stderr)
    for e in errors:
        print(f" - {e}", file=sys.stderr)
    sys.exit(1)
print(f"PASS: OpenAPI 3.1 valid ({len(operations)} operations); {len(names)} MCP tools valid against JSON Schema 2020-12 with matching scopes; export schemas valid.")

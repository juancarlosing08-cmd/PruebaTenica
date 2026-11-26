{#
  Override del macro estándar de dbt: cuando un modelo declara un schema
  custom (ver +schema: gold en dbt_project.yml), se usa exactamente ese
  nombre en vez del comportamiento por defecto de dbt (concatenar
  "<schema_del_profile>_<custom>", ej. "silver_gold") -- así
  lakehouse.gold.* y lakehouse.silver.* quedan como dos namespaces
  separados y claros, igual que se documenta en el README.
#}
{% macro generate_schema_name(custom_schema_name, node) -%}
    {%- if custom_schema_name is none -%}
        {{ target.schema }}
    {%- else -%}
        {{ custom_schema_name | trim }}
    {%- endif -%}
{%- endmacro %}

{{/*
Étiquettes communes à toutes les ressources : Helm et kubectl s'en servent pour
retrouver ce qui appartient à cette installation (kubectl get all -l app.kubernetes.io/instance=coworking).
*/}}
{{- define "coworking.labels" -}}
app.kubernetes.io/part-of: coworking-booking
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end }}

{{/* Image complète d'un service : image "backend" -> ghcr.io/.../coworking-booking-backend:<tag> */}}
{{- define "coworking.image" -}}
{{ .root.Values.image.registry }}/coworking-booking-{{ .name }}:{{ .root.Values.image.tag | default .root.Chart.AppVersion }}
{{- end }}

{{/* Lecture d'une clé du Secret partagé, en variable d'environnement. */}}
{{- define "coworking.secretEnv" -}}
- name: {{ .env }}
  valueFrom:
    secretKeyRef:
      name: {{ .root.Values.existingSecret }}
      key: {{ .key }}
{{- end }}

{{/* Notification Discord (AlertmanagerConfig) : titre "ALERTE" ou "RÉSOLU", puis une ligne par alerte. */}}
{{- define "coworking.discordConfig" -}}
- apiURL:
    name: {{ .Values.monitoring.notifications.secretName }}
    key: discord-webhook-url
  sendResolved: true
  title: {{`'{{ if eq .Status "firing" }}🔴 ALERTE{{ else }}✅ RÉSOLU{{ end }} : {{ .CommonAnnotations.summary }}'`}}
  message: {{`'{{ range .Alerts }}[{{ .Labels.severity }}] {{ .Annotations.description }}{{ "\n" }}{{ end }}'`}}
{{- end }}

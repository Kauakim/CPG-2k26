FROM nginx:alpine

# Remove a configuracao padrao do Nginx
RUN rm -f /etc/nginx/conf.d/default.conf

# Copia a configuracao preparada para Unity WebGL
COPY nginx.conf /etc/nginx/conf.d/default.conf

# Copia os arquivos do build WebGL (publicados na branch deploy-webgl)
COPY . /usr/share/nginx/html

# Evita expor arquivos de configuracao da imagem
RUN rm -f /usr/share/nginx/html/Dockerfile /usr/share/nginx/html/nginx.conf

EXPOSE 80

CMD ["nginx", "-g", "daemon off;"]


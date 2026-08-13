import { defineConfig } from 'vite';
import fs from 'fs';
import path from 'path';

function downloadsPlugin() {
  const generateList = () => {
    // 1. Generate downloads.json
    const filesDir = path.join(process.cwd(), 'public/files');
    const destFile = path.join(process.cwd(), 'public/downloads.json');
    let fileList = [];
    if (fs.existsSync(filesDir)) {
      const files = fs.readdirSync(filesDir);
      const downloadFiles = files.filter(file => {
        const ext = path.extname(file).toLowerCase();
        const filePath = path.join(filesDir, file);
        return ext !== '.txt' && ext !== '.json' && fs.existsSync(filePath) && fs.statSync(filePath).isFile();
      });

      fileList = downloadFiles.map(file => {
        const filePath = path.join(filesDir, file);
        const stats = fs.statSync(filePath);
        
        const ext = path.extname(file);
        const baseName = path.basename(file, ext);
        const descPath = path.join(filesDir, `${baseName}.txt`);
        let description = "No description available.";
        if (fs.existsSync(descPath)) {
          description = fs.readFileSync(descPath, 'utf8').trim();
        }

        return {
          name: file,
          size: stats.size,
          description: description,
          url: `/${file}`
        };
      });
    }
    // Ensure public folder exists
    const publicDir = path.join(process.cwd(), 'public');
    if (!fs.existsSync(publicDir)) {
      fs.mkdirSync(publicDir);
    }
    fs.writeFileSync(destFile, JSON.stringify(fileList, null, 2));

    // 2. Generate videos.json
    const videosDir = path.join(process.cwd(), 'public/videos');
    const videosDestFile = path.join(process.cwd(), 'public/videos.json');
    let videoList = [];
    if (fs.existsSync(videosDir)) {
      const files = fs.readdirSync(videosDir);
      const videoFiles = files.filter(file => {
        const ext = path.extname(file).toLowerCase();
        const filePath = path.join(videosDir, file);
        return (ext === '.mp4' || ext === '.webm' || ext === '.ogg') && fs.existsSync(filePath) && fs.statSync(filePath).isFile();
      });

      videoList = videoFiles.map(file => {
        const filePath = path.join(videosDir, file);
        const stats = fs.statSync(filePath);
        
        const ext = path.extname(file);
        const baseName = path.basename(file, ext);
        const descPath = path.join(videosDir, `${baseName}.txt`);
        let description = "No description available.";
        if (fs.existsSync(descPath)) {
          description = fs.readFileSync(descPath, 'utf8').trim();
        }

        return {
          name: file,
          size: stats.size,
          description: description,
          url: `/videos/${file}`
        };
      });
    }
    fs.writeFileSync(videosDestFile, JSON.stringify(videoList, null, 2));
  };

  return {
    name: 'downloads-plugin',
    buildStart() {
      generateList();
    },
    configureServer(server) {
      generateList();
      
      // Watch public directories and regenerate when contents change
      const watchDir = (dirPath) => {
        if (fs.existsSync(dirPath)) {
          try {
            fs.watch(dirPath, () => {
              try {
                generateList();
              } catch (e) {}
            });
          } catch (e) {}
        }
      };
      watchDir(path.join(process.cwd(), 'public/files'));
      watchDir(path.join(process.cwd(), 'public/videos'));

      // Serve root files from public/files (e.g. website/filename.zip)
      server.middlewares.use((req, res, next) => {
        const urlPath = req.url.split('?')[0]; // Strip query params
        const decodedUrl = decodeURIComponent(urlPath);
        
        // Intercept json queries to regenerate lists dynamically every time they are requested
        if (decodedUrl === '/downloads.json' || decodedUrl === '/videos.json') {
          try {
            generateList();
          } catch (e) {
            console.error('Error generating asset list:', e);
          }
        }

        const fileName = path.basename(decodedUrl);
        if (!fileName || fileName === 'files' || fileName === 'videos' || decodedUrl.endsWith('/')) {
          return next();
        }

        const filePath = path.join(process.cwd(), 'public/files', fileName);
        
        if (fs.existsSync(filePath) && fs.statSync(filePath).isFile() && !fileName.endsWith('.txt') && !fileName.endsWith('.json')) {
          const ext = path.extname(fileName).toLowerCase();
          let contentType = 'application/octet-stream';
          if (ext === '.zip') contentType = 'application/zip';
          else if (ext === '.exe') contentType = 'application/x-msdownload';
          
          res.setHeader('Content-Type', contentType);
          res.setHeader('Content-Disposition', `attachment; filename="${fileName}"`);
          const fileStream = fs.createReadStream(filePath);
          fileStream.pipe(res);
          return;
        }
        next();
      });
    }
  };
}

export default defineConfig({
  plugins: [downloadsPlugin()],
  server: {
    watch: {
      ignored: [
        '**/public/**',
        '**/AppData/**',
        '**/Roaming/**',
        '**/.gemini/**'
      ]
    }
  }
});

        // ===========================
        // VIEWER PREMIUM
        // ===========================

        let galleryImages = [];
        let currentIndex = 0;

        function updateGalleryImages() {
            galleryImages = Array.from(document.querySelectorAll(".card img"));
        }

        updateGalleryImages();

        // Ouvrir le viewer
        document.addEventListener("click", function(e) {
            if (e.target.tagName === "IMG" && e.target.closest(".card")) {
                currentIndex = galleryImages.indexOf(e.target);

                const viewer = document.getElementById("viewer");
                const viewerImg = document.getElementById("viewer-img");

                viewerImg.src = e.target.src;
                viewer.style.display = "flex";

                viewerImg.classList.add("zoom-in");
                setTimeout(() => viewerImg.classList.remove("zoom-in"), 300);
            }
        });

        // Fermer le viewer
        document.getElementById("viewer").addEventListener("click", function(e) {
            if (e.target.id === "viewer") {
                this.style.display = "none";
            }
        });

        // Navigation ← →
        document.getElementById("viewer-prev").addEventListener("click", function(e) {
            e.stopPropagation();
            currentIndex = (currentIndex - 1 + galleryImages.length) % galleryImages.length;
            document.getElementById("viewer-img").src = galleryImages[currentIndex].src;
        });

        document.getElementById("viewer-next").addEventListener("click", function(e) {
            e.stopPropagation();
            currentIndex = (currentIndex + 1) % galleryImages.length;
            document.getElementById("viewer-img").src = galleryImages[currentIndex].src;
        });

        // Navigation clavier
        document.addEventListener("keydown", function(e) {
            const viewer = document.getElementById("viewer");
            if (viewer.style.display !== "flex") return;

            if (e.key === "ArrowLeft") {
                currentIndex = (currentIndex - 1 + galleryImages.length) % galleryImages.length;
                document.getElementById("viewer-img").src = galleryImages[currentIndex].src;
            }
            if (e.key === "ArrowRight") {
                currentIndex = (currentIndex + 1) % galleryImages.length;
                document.getElementById("viewer-img").src = galleryImages[currentIndex].src;
            }
            if (e.key === "Escape") {
                viewer.style.display = "none";
            }
        });

        // ===========================
        // CHAMP DE POINTS ANIMÉ
        // ===========================

        (function () {
            const canvas = document.getElementById("fond-particules");
            if (!canvas || !canvas.getContext) return;

            const ctx = canvas.getContext("2d");
            const mouvementReduit = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

            const ECART = 11;        // espacement de la grille, en pixels
            const AMPLITUDE = 78;    // hauteur de la vague
            const TAILLE = 2;        // côté d un point

            let largeur = 0;
            let hauteur = 0;
            let colonnes = 0;
            let rangees = 0;

            // Positions calculées une fois par image, stockées à plat : pas d objet
            // créé à chaque rafraîchissement.
            let px = new Float32Array(0);
            let py = new Float32Array(0);
            let po = new Float32Array(0);

            let image = null;

            function mesurer() {
                const dpr = Math.min(window.devicePixelRatio || 1, 2);

                largeur = window.innerWidth;
                hauteur = window.innerHeight;

                canvas.width = Math.floor(largeur * dpr);
                canvas.height = Math.floor(hauteur * dpr);
                canvas.style.width = largeur + "px";
                canvas.style.height = hauteur + "px";

                ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

                colonnes = Math.max(1, Math.ceil((largeur - ECART) / ECART));
                rangees = Math.max(1, Math.ceil((hauteur - ECART) / ECART));

                const total = colonnes * rangees;
                px = new Float32Array(total);
                py = new Float32Array(total);
                po = new Float32Array(total);
            }

            function dessiner(temps) {
                ctx.clearRect(0, 0, largeur, hauteur);

                // Trois ondes de périodes différentes : la somme donne une vague
                // qui se creuse et se replie, jamais tout à fait la même.
                for (let r = 0; r < rangees; r++) {
                    const y = (r + 1) * ECART;

                    for (let c = 0; c < colonnes; c++) {
                        const x = (c + 1) * ECART;
                        const i = r * colonnes + c;

                        const onde =
                            Math.sin(x / 145 + temps / 2400) +
                            Math.sin(y / 120 - temps / 2800) +
                            Math.sin((x + y) / 165 + temps / 3200);

                        px[i] = x + onde * AMPLITUDE * 0.60;
                        py[i] = y + onde * AMPLITUDE;
                        po[i] = onde;
                    }
                }

                // Le maillage : un seul tracé pour tous les segments, sinon chaque
                // trait coûterait un appel.
                ctx.strokeStyle = "#4fc3f7";
                ctx.lineWidth = 1;
                ctx.globalAlpha = 0.09;
                ctx.beginPath();

                for (let r = 0; r < rangees; r++) {
                    for (let c = 0; c < colonnes; c++) {
                        const i = r * colonnes + c;

                        if (c + 1 < colonnes) {
                            const d = i + 1;
                            ctx.moveTo(px[i], py[i]);
                            ctx.lineTo(px[d], py[d]);
                        }

                        if (r + 1 < rangees) {
                            const b = i + colonnes;
                            ctx.moveTo(px[i], py[i]);
                            ctx.lineTo(px[b], py[b]);
                        }
                    }
                }

                ctx.stroke();

                // Les points par-dessus, d autant plus visibles que la crête est haute.
                ctx.fillStyle = "#4fc3f7";

                for (let i = 0; i < px.length; i++) {
                    ctx.globalAlpha = 0.22 + 0.34 * ((po[i] + 3) / 6);
                    ctx.fillRect(px[i], py[i], TAILLE, TAILLE);
                }

                ctx.globalAlpha = 1;
            }

            function animer(temps) {
                dessiner(temps);
                image = requestAnimationFrame(animer);
            }

            function demarrer() {
                if (image === null) image = requestAnimationFrame(animer);
            }

            function arreter() {
                if (image !== null) {
                    cancelAnimationFrame(image);
                    image = null;
                }
            }

            mesurer();

            if (mouvementReduit) {
                dessiner(0);
            } else {
                demarrer();

                // Un onglet caché ne consomme rien.
                document.addEventListener("visibilitychange", () => {
                    if (document.hidden) arreter();
                    else demarrer();
                });
            }

            let attente = null;
            window.addEventListener("resize", () => {
                clearTimeout(attente);
                attente = setTimeout(() => {
                    mesurer();
                    if (mouvementReduit) dessiner(0);
                }, 200);
            });
        })();
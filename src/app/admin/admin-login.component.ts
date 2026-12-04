import { Component } from '@angular/core';
import { Router } from '@angular/router';
import { AwfaceService } from '../awface/awface.service';
import { AWFACE_VERSION } from '../core/release-version';

@Component({
  selector: 'app-admin-login',
  templateUrl: './admin-login.component.html',
  styleUrls: ['./admin.component.scss'],
})
export class AdminLoginComponent {
  readonly awfaceVersion = AWFACE_VERSION;
  email = '';
  password = '';
  error = '';

  constructor(private awfaceService: AwfaceService, private router: Router) {}

  login(): void {
    this.error = '';

    this.awfaceService.loginAdminRemote({ email: this.email, password: this.password }).subscribe(authenticated => {
      this.password = '';
      if (authenticated) {
        this.router.navigateByUrl(this.awfaceService.getAdminHomeUrl());
        return;
      }

      this.error = 'Login ou senha inválidos, ou muitas tentativas. Aguarde um minuto e tente novamente.';
    });
  }
}
